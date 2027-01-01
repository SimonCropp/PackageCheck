namespace PackageCheck;

/// <summary>
/// What the packages of one ecosystem are measured with.
/// </summary>
/// <param name="Feed">Where they come from.</param>
/// <param name="Malware">The packages of that kind reported as malicious. Null to look nothing up.</param>
/// <param name="Owners">
/// Makes what knows who owns those, from the list with any exemptions applied. Null to ask nothing.
/// </param>
/// <param name="OwnerSearch">Asked who owns what. Null to ask nothing.</param>
record PackageSource(
    IPackageFeed Feed,
    IMalwareList? Malware = null,
    Func<IMalwareList, IMalwareOwners>? Owners = null,
    IOwnerSearch? OwnerSearch = null);

class Runner(
    IReadOnlyList<PackageSource> sources,
    FactsCache? cache,
    TextWriter output,
    TimeProvider? time = null,
    ISourceHost? host = null)
{
    // More than this about one repository is a list nobody reads to the end
    const int noteLimit = 10;

    sealed record Measurer(PackageSource Source, PackageChecker Checker, MalwareExemptions? Exemptions, IMalwareOwners? Owners)
    {
        public Ecosystem Ecosystem => Source.Feed.Ecosystem;
    }

    readonly TimeProvider time = time ?? TimeProvider.System;

    public async Task<int> Run(Options options, Cancel cancel = default)
    {
        var directories = RepositoryScanner.FindRepositories(options.Paths.Count == 0 ? [Environment.CurrentDirectory] : options.Paths);
        var repositories = directories
            .Select(_ => RepositoryScanner.Scan(_, options.Transitive))
            .ToList();
        var wanted = repositories
            .SelectMany(_ => _.Packages)
            .DistinctBy(Key)
            .ToList();
        await output.WriteLineAsync($"{Count(repositories.Count, "repository", "repositories")}, {Count(wanted.Count, "package version", "package versions")}", cancel);

        // Nothing is asked about a kind of package that is not in use
        var measurers = sources
            .Where(source => wanted.Any(_ => _.Ecosystem == source.Feed.Ecosystem))
            .Select(_ => Create(_, options))
            .ToDictionary(_ => _.Ecosystem);
        if (options.History is { } releases)
        {
            if (measurers.Count == 0)
            {
                await output.WriteLineAsync("Nothing to compare", cancel);
            }

            foreach (var (ecosystem, measurer) in measurers.OrderBy(_ => _.Key))
            {
                var used = wanted
                    .Where(_ => _.Ecosystem == ecosystem)
                    .ToList();
                await new HistoryRun(measurer.Source.Feed, measurer.Checker, output).Run(used, releases, cancel);
            }

            return 0;
        }

        var measures = new ConcurrentDictionary<string, PackageMeasure>(StringComparer.Ordinal);
        var failures = new ConcurrentBag<(string Package, string Message)>();
        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = 8,
            CancellationToken = cancel
        };
        await Parallel.ForEachAsync(
            wanted,
            parallel,
            async (package, token) =>
            {
                try
                {
                    measures[Key(package)] = await measurers[package.Ecosystem].Checker.Check(package, token);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    failures.Add(($"{package.Ecosystem.Title(package.Id)} {package.Version}", exception.Message));
                }
            });

        // A snapshot written from part of the answer would show packages vanishing that have not
        if (!failures.IsEmpty)
        {
            await output.WriteLineAsync(cancel);
            await output.WriteLineAsync("Could not measure:", cancel);
            // One cause, such as a request limit, stops many packages at once and is said once
            foreach (var cause in failures.GroupBy(_ => _.Message).OrderBy(_ => _.Key, StringComparer.Ordinal))
            {
                var packages = cause
                    .Select(_ => _.Package)
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var named = packages.Count <= 3
                    ? string.Join(", ", packages)
                    : $"{string.Join(", ", packages.Take(3))} and {packages.Count - 3} more";
                await output.WriteLineAsync($"  {named}: {cause.Key}", cancel);
            }

            await output.WriteLineAsync("No snapshot was written or compared.", cancel);
            return 2;
        }

        var all = measures
            .Values
            .OrderBy(_ => _.Ecosystem)
            .ThenBy(_ => _.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(_ => _.Id, StringComparer.Ordinal)
            .ThenBy(_ => NuGetVersion.Parse(_.Version))
            .ToList();
        foreach (var measurer in measurers.Values.OrderBy(_ => _.Ecosystem))
        {
            await ReportLookups(
                measurer,
                all
                    .Where(_ => _.Ecosystem == measurer.Ecosystem)
                    .ToList(),
                cancel);
        }

        ReportExemptions(
            measurers
                .Values
                .Select(_ => _.Exemptions)
                .OfType<MalwareExemptions>()
                .ToList());

        WriteSummary(all, options.Verbose);

        var differs = false;
        await output.WriteLineAsync(cancel);
        if (options.Snapshot != null)
        {
            var usedBy = repositories
                .SelectMany(repository => repository.Packages.Select(_ => (Title: measures[Key(_)].Title(), repository.Name)))
                .GroupBy(_ => _.Title, EcosystemText.TitleComparer)
                .ToDictionary(
                    _ => _.Key,
                    IReadOnlyList<string> (_) => _
                        .Select(use => use.Name)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Order(StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    EcosystemText.TitleComparer);
            foreach (var repository in repositories)
            {
                await WriteNotes(repository);
            }

            var result = await SnapshotStore.Compare(options.Snapshot, SnapshotRenderer.Render(all, usedBy), options.Accept, cancel);
            differs = Report(Path.GetFileName(result.Path), result, options.Strict);
        }
        else
        {
            foreach (var repository in repositories)
            {
                foreach (var id in repository.Unresolved)
                {
                    await output.WriteLineAsync($"{repository.Name}: version of {id} could not be worked out, so it was not measured", cancel);
                }

                await WriteNotes(repository);

                if (repository.Packages.Count == 0)
                {
                    await output.WriteLineAsync($"{repository.Name}: no packages found", cancel);
                    continue;
                }

                var content = SnapshotRenderer.Render(repository.Packages.Select(_ => measures[Key(_)]));
                var result = await SnapshotStore.Compare(Path.Combine(repository.Directory, SnapshotStore.DefaultFileName), content, options.Accept, cancel);
                differs |= Report(repository.Name, result, options.Strict);
            }
        }

        var malicious = ReportMalware(all);
        var young = options.Cooldown is { } days && ReportCooldown(all, days);
        return differs || malicious || young ? 1 : 0;
    }

    Measurer Create(PackageSource source, Options options)
    {
        var malware = source.Malware;
        var exemptions = malware == null || options.IgnoreMalwareReports.Count == 0
            ? null
            : new MalwareExemptions(malware, options.IgnoreMalwareReports);
        // Built over the exemptions, so that a report set aside counts against no owner either
        var owners = malware == null || options.NoMalwareOwners
            ? null
            : source.Owners?.Invoke(exemptions ?? malware);
        var checker = new PackageChecker(source.Feed, cache, time, host, exemptions ?? malware, owners, options.NoOwnerSearch ? null : source.OwnerSearch);
        return new(source, checker, exemptions, owners);
    }

    // Said so that a run that found nothing can be told from a run that looked nothing up
    async Task ReportLookups(Measurer measurer, List<PackageMeasure> measures, Cancel cancel)
    {
        var isNpm = measurer.Ecosystem == Ecosystem.Npm;
        var kind = isNpm ? "malicious npm" : "malicious";
        if (measurer.Source.Malware is { } malware)
        {
            var listed = measures.Count(_ => _.MalwareFindings().Any());
            var known = Count(await malware.CountPackages(cancel), $"{kind} package", $"{kind} packages");
            await output.WriteLineAsync($"Looked up in a list of {known}: {(listed == 0 ? "none in use" : $"{listed} in use")}", cancel);
        }

        if (measurer.Owners is { } owners)
        {
            var sharing = measures.Count(_ => _.Release.Findings.Any(finding => finding.Rule == "PC116"));
            var known = await owners.CountOwners(cancel);
            var found = known == 0
                ? "none"
                : sharing == 0
                    ? $"{known}, none with a package in use"
                    : $"{known}. Packages in use that share one: {sharing}";
            // Of the npm packages on the list, only those that owners of packages in use have are known
            await output.WriteLineAsync($"{(isNpm ? "Owners of npm packages in use who also own a listed one" : "Owners of listed packages still on nuget.org")}: {found}", cancel);
        }
    }

    // Everything in use has been looked up by now, so an exemption nothing met is one nothing needs. A
    // report is about one kind of package, so the list of the other kind never meets it.
    void ReportExemptions(IReadOnlyList<MalwareExemptions> exemptions)
    {
        var used = exemptions
            .SelectMany(_ => _.Used)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (used.Count > 0)
        {
            output.WriteLine($"Malware reports set aside: {string.Join(", ", used)}");
        }

        var unused = exemptions
            .SelectMany(_ => _.Unused)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Except(used, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (unused.Count > 0)
        {
            output.WriteLine($"Set aside, and naming nothing in use: {string.Join(", ", unused)}");
        }
    }

    async Task WriteNotes(RepositoryPackages repository)
    {
        foreach (var note in repository.Notes.Take(noteLimit))
        {
            await  output.WriteLineAsync($"{repository.Name}: {note}");
        }

        if (repository.Notes.Count > noteLimit)
        {
            await output.WriteLineAsync($"{repository.Name}: and {repository.Notes.Count - noteLimit} more like these");
        }
    }

    // Everything else a snapshot records can be looked at and accepted. Malware cannot: it is said, and
    // fails the run, for as long as it is in use.
    bool ReportMalware(List<PackageMeasure> measures)
    {
        var listed = measures
            .Where(_ => _.MalwareFindings().Any())
            .ToList();
        if (listed.Count == 0)
        {
            return false;
        }

        output.WriteLine();
        output.WriteLine("Listed as malicious:");
        foreach (var measure in listed)
        {
            foreach (var finding in measure.MalwareFindings())
            {
                output.WriteLine($"  {measure.Title()} {measure.Version}: {finding.Message}");
            }
        }

        output.WriteLine("The run fails for as long as these are in use, whatever the snapshot says.");
        return true;
    }

    // nuget.org takes ids that differ only in case for one package, and npm does not
    static string Key(UsedPackage package)
    {
        if (package.Ecosystem == Ecosystem.Npm)
        {
            return $"npm:{package.Id}/{package.Version}/{package.Source}";
        }

        return $"{package.Id}/{package.Version}".ToLowerInvariant();
    }

    static string Count(int count, string one, string many) =>
        $"{count} {(count == 1 ? one : many)}";

    void WriteSummary(List<PackageMeasure> measures, bool verbose)
    {
        output.WriteLine();
        output.WriteLine($"Release      {Tally(measures, _ => _.Release.Verdict.ToString(), "Pass", "Hold", "Block", "Unknown")}");
        output.WriteLine($"Integrity    {Tally(measures, _ => MeasureText.Describe(_.Integrity.Level), "Attested", "Source linked", "Declared", "None", "Unknown")}");
        output.WriteLine($"Stewardship  {Tally(measures, _ => MeasureText.Describe(_.Stewardship.State), "Active", "Stable", "At risk", "Stalled", "Ended", "Unknown")}");
        output.WriteLine($"Exposure     {Tally(measures, _ => _.Exposure.Level.ToString(), "None", "Low", "Moderate", "High", "Critical", "Unknown")}");

        var listed = verbose ? measures : measures.Where(_ => _.NeedsAttention()).ToList();
        if (listed.Count == 0)
        {
            return;
        }

        output.WriteLine();
        output.WriteLine(verbose ? "Packages:" : "Needs attention:");
        foreach (var measure in listed)
        {
            output.WriteLine($"  {measure.Title()} {measure.Version}: {measure.Release.Verdict}, {MeasureText.Describe(measure.Integrity.Level)}, {MeasureText.Describe(measure.Stewardship.State)}, {measure.Exposure.Level}");
            var findings = measure
                .Release
                .Findings
                .Concat(measure.Stewardship.Findings)
                .Concat(measure.Exposure.Findings)
                .Where(_ => verbose || !_.IsNote)
                .Distinct();
            foreach (var finding in findings)
            {
                output.WriteLine($"    {finding.Rule}: {finding.Message}");
            }
        }
    }

    static string Tally(List<PackageMeasure> measures, Func<PackageMeasure, string> answer, params string[] order)
    {
        var counts = measures
            .GroupBy(answer)
            .ToDictionary(_ => _.Key, _ => _.Count());
        return string.Join(
            ", ",
            order
                .Where(counts.ContainsKey)
                .Select(_ => $"{_} {counts[_]}"));
    }

    // A finding that has gone away leaves nothing to look at, so it is said and does not fail the run.
    // The snapshot goes on naming it until someone accepts, which strict is for those who mind.
    bool Report(string name, SnapshotResult result, bool strict)
    {
        var eased = result.Outcome == SnapshotOutcome.Eased && !strict;
        switch (result.Outcome)
        {
            case SnapshotOutcome.Matches:
                output.WriteLine($"{name}: matches the snapshot");
                return false;
            case SnapshotOutcome.Accepted:
                output.WriteLine($"{name}: {(result.IsFirst ? "first snapshot written to" : "snapshot updated at")} {result.Path}");
                break;
            default:
                var found = result.IsFirst
                    ? "no snapshot yet"
                    : eased
                        ? "nothing new, and the snapshot has findings that have gone away"
                        : "differs from the snapshot";
                output.WriteLine($"{name}: {found}. Run again with --accept to keep {result.ReceivedPath}");
                break;
        }

        foreach (var change in result.Changes)
        {
            output.WriteLine($"    {change}");
        }

        return result.Outcome == SnapshotOutcome.Differs ||
               (result.Outcome == SnapshotOutcome.Eased && strict);
    }

    bool ReportCooldown(List<PackageMeasure> measures, int days)
    {
        var now = time.GetUtcNow();
        var young = measures
            .Where(_ => _.Published is { } published && now - published < TimeSpan.FromDays(days))
            .ToList();
        if (young.Count == 0)
        {
            return false;
        }

        output.WriteLine();
        output.WriteLine($"Published fewer than {days} days ago:");
        foreach (var measure in young)
        {
            output.WriteLine($"  {measure.Title()} {measure.Version} ({measure.Published:yyyy-MM-dd})");
        }

        return true;
    }
}
