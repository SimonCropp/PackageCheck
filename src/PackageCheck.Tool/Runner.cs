namespace PackageCheck;

class Runner(
    IPackageFeed feed,
    FactsCache? cache,
    TextWriter output,
    TimeProvider? time = null,
    ISourceHost? host = null,
    IMalwareList? malware = null,
    IOwnerSearch? ownerSearch = null)
{
    readonly TimeProvider time = time ?? TimeProvider.System;

    public async Task<int> Run(Options options, Cancel cancel = default)
    {
        var directories = RepositoryScanner.FindRepositories(options.Paths.Count == 0 ? [Environment.CurrentDirectory] : options.Paths);
        var repositories = directories
            .Select(_ => RepositoryScanner.Scan(_, options.Transitive))
            .ToList();
        var wanted = repositories
            .SelectMany(_ => _.Packages)
            .DistinctBy(Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        output.WriteLine($"{Count(repositories.Count, "repository", "repositories")}, {Count(wanted.Count, "package version", "package versions")}");

        var exemptions = malware == null || options.IgnoreMalwareReports.Count == 0
            ? null
            : new MalwareExemptions(malware, options.IgnoreMalwareReports);
        // Built over the exemptions, so that a report set aside counts against no owner either
        var owners = malware == null || options.NoMalwareOwners
            ? null
            : new MalwareOwners(exemptions ?? malware, feed, cache?.Directory, time);
        var checker = new PackageChecker(feed, cache, time, host, exemptions ?? malware, owners, options.NoOwnerSearch ? null : ownerSearch);
        if (options.History is { } releases)
        {
            return await new HistoryRun(feed, checker, output).Run(wanted, releases, cancel);
        }

        var measures = new ConcurrentDictionary<string, PackageMeasure>(StringComparer.OrdinalIgnoreCase);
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
                    measures[Key(package)] = await checker.Check(package.Id, package.Version, token);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failures.Add(($"{package.Id} {package.Version}", exception.Message));
                }
            });

        // A snapshot written from part of the answer would show packages vanishing that have not
        if (!failures.IsEmpty)
        {
            output.WriteLine();
            output.WriteLine("Could not measure:");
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
                output.WriteLine($"  {named}: {cause.Key}");
            }

            output.WriteLine("No snapshot was written or compared.");
            return 2;
        }

        var all = measures
            .Values
            .OrderBy(_ => _.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(_ => NuGetVersion.Parse(_.Version))
            .ToList();
        // Said so that a run that found nothing can be told from a run that looked nothing up
        if (malware != null && all.Count > 0)
        {
            var listed = all.Count(_ => _.MalwareFindings().Any());
            var known = Count(await malware.CountPackages(cancel), "malicious package", "malicious packages");
            output.WriteLine($"Looked up in a list of {known}: {(listed == 0 ? "none in use" : $"{listed} in use")}");
        }

        if (owners != null && all.Count > 0)
        {
            var sharing = all.Count(_ => _.Release.Findings.Any(finding => finding.Rule == "PC116"));
            var known = await owners.CountOwners(cancel);
            var found = known == 0
                ? "none"
                : sharing == 0
                    ? $"{known}, none with a package in use"
                    : $"{known}. Packages in use that share one: {sharing}";
            output.WriteLine($"Owners of listed packages still on nuget.org: {found}");
        }

        // Everything in use has been looked up by now, so an exemption nothing met is one nothing needs
        if (exemptions != null)
        {
            if (exemptions.Used.Count > 0)
            {
                output.WriteLine($"Malware reports set aside: {string.Join(", ", exemptions.Used)}");
            }

            if (exemptions.Unused.Count > 0)
            {
                output.WriteLine($"Set aside, and naming nothing in use: {string.Join(", ", exemptions.Unused)}");
            }
        }

        WriteSummary(all, options.Verbose);

        var differs = false;
        output.WriteLine();
        if (options.Snapshot != null)
        {
            var usedBy = repositories
                .SelectMany(repository => repository.Packages.Select(_ => (measures[Key(_)].Id, repository.Name)))
                .GroupBy(_ => _.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    _ => _.Key,
                    IReadOnlyList<string> (_) => _
                        .Select(use => use.Name)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Order(StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    StringComparer.OrdinalIgnoreCase);
            var result = await SnapshotStore.Compare(options.Snapshot, SnapshotRenderer.Render(all, usedBy), options.Accept, cancel);
            differs = Report(Path.GetFileName(result.Path), result, options.Strict);
        }
        else
        {
            foreach (var repository in repositories)
            {
                foreach (var id in repository.Unresolved)
                {
                    output.WriteLine($"{repository.Name}: version of {id} could not be worked out, so it was not measured");
                }

                if (repository.Packages.Count == 0)
                {
                    output.WriteLine($"{repository.Name}: no packages found");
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
                output.WriteLine($"  {measure.Id} {measure.Version}: {finding.Message}");
            }
        }

        output.WriteLine("The run fails for as long as these are in use, whatever the snapshot says.");
        return true;
    }

    static string Key(UsedPackage package) =>
        $"{package.Id}/{package.Version}";

    static string Count(int count, string one, string many) =>
        $"{count} {(count == 1 ? one : many)}";

    void WriteSummary(List<PackageMeasure> measures, bool verbose)
    {
        output.WriteLine();
        output.WriteLine($"Release      {Tally(measures, _ => _.Release.Verdict.ToString(), "Pass", "Hold", "Block", "Unknown")}");
        output.WriteLine($"Integrity    {Tally(measures, _ => MeasureText.Describe(_.Integrity.Level), "Source linked", "Declared", "None", "Unknown")}");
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
            output.WriteLine($"  {measure.Id} {measure.Version}: {measure.Release.Verdict}, {MeasureText.Describe(measure.Integrity.Level)}, {MeasureText.Describe(measure.Stewardship.State)}, {measure.Exposure.Level}");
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
            output.WriteLine($"  {measure.Id} {measure.Version} ({measure.Published:yyyy-MM-dd})");
        }

        return true;
    }
}
