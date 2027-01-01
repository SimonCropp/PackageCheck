namespace PackageCheck;

/// <summary>
/// A back-test of the release rules: runs them over releases that have already happened, so that how
/// often each rule fires on ordinary releases is measured and not guessed.
/// </summary>
class HistoryRun(IPackageFeed feed, PackageChecker checker, TextWriter output)
{
    const long sizeLimit = 25 * 1024 * 1024;

    readonly StringComparer ids = feed.Ecosystem.IdComparer();

    // Findings that hold for the package whatever the release did: how its id is spelled, who it claims
    // to be from, what the malware list says of it, and where the version stands on the feed today
    static readonly string[] standing = ["PC106", "PC107", "PC108", "PC109", "PC110", "PC114", "PC115", "PC116", "PC117", "PC151", "PC152", "PC153"];

    public async Task<int> Run(IReadOnlyList<UsedPackage> used, int count, Cancel cancel)
    {
        var packages = used
            // One that comes from elsewhere is only in name the package the feed has
            .Where(_ => _.Source == null)
            .GroupBy(_ => _.Id, ids)
            .Select(_ => (Id: _.Key, Version: _.Max(package => NuGetVersion.Parse(package.Version))!))
            .ToList();
        var measures = new ConcurrentBag<PackageMeasure>();
        var skipped = new ConcurrentBag<string>();
        var failures = new ConcurrentBag<string>();
        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = 8,
            CancellationToken = cancel
        };
        await Parallel.ForEachAsync(
            packages,
            parallel,
            async (package, token) =>
            {
                try
                {
                    var size = await feed.GetPackageSize(package.Id, package.Version.ToNormalizedString(), token);
                    if (size > sizeLimit)
                    {
                        skipped.Add($"{package.Id} ({size / 1024 / 1024} MB)");
                        return;
                    }

                    var versions = await feed.GetVersions(package.Id, token);
                    foreach (var release in Releases(versions, package.Version, count))
                    {
                        measures.Add(await checker.Check(package.Id, release, token));
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    failures.Add($"{package.Id}: {exception.Message}");
                }
            });

        Report(measures, skipped, failures);
        return 0;
    }

    // The listed releases up to the one in use. Prereleases count only when a prerelease is what is in use.
    static IEnumerable<string> Releases(IReadOnlyList<VersionInfo> versions, NuGetVersion upTo, int count) =>
        versions
            .Where(_ => _.Listed)
            .Select(_ => NuGetVersion.Parse(_.Version))
            .Where(_ => _ <= upTo)
            .Where(_ => upTo.IsPrerelease || !_.IsPrerelease)
            .Order()
            .TakeLast(count)
            .Select(_ => _.ToNormalizedString());

    void Report(IReadOnlyCollection<PackageMeasure> measures, IReadOnlyCollection<string> skipped, IReadOnlyCollection<string> failures)
    {
        var compared = measures
            .Where(_ => _.Release.ComparedWith != null)
            .OrderBy(_ => _.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(_ => NuGetVersion.Parse(_.Version))
            .ToList();
        var packages = compared
            .Select(_ => _.Id)
            .Distinct(ids)
            .Count();
        var held = compared
            .Where(_ => Changes(_).Any())
            .ToList();

        output.WriteLine();
        if (feed.Ecosystem == Ecosystem.Npm)
        {
            output.WriteLine("npm packages");
        }

        output.WriteLine($"{compared.Count} releases of {packages} packages, each compared with the release before it");
        output.WriteLine($"{measures.Count - compared.Count} more had no earlier release to compare with");
        output.WriteLine();
        output.WriteLine($"Held or blocked for what the release changed: {held.Count} of {compared.Count} ({Percent(held.Count, compared.Count)})");
        output.WriteLine($"  of which blocked: {held.Count(_ => _.Release.Verdict == ReleaseVerdict.Block)}");
        output.WriteLine($"Packages with at least one such release: {held.Select(_ => _.Id).Distinct(ids).Count()} of {packages}");

        output.WriteLine();
        output.WriteLine("Rule   Releases  Packages");
        var rules = compared
            .SelectMany(measure => measure.Release.Findings.Select(_ => (Finding: _, measure.Id)))
            .GroupBy(_ => _.Finding.Rule)
            .OrderBy(_ => _.Key, StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            var kind = standing.Contains(rule.Key) ? "  (standing, not a change)" : rule.First().Finding.IsNote ? "  (note)" : "";
            var named = rule
                .Select(_ => _.Id)
                .Distinct(ids)
                .Count();
            // A release can carry one rule twice (two new dependencies), and is counted once
            var releases = compared.Count(measure => measure.Release.Findings.Any(_ => _.Rule == rule.Key));
            output.WriteLine($"{rule.Key}  {releases,8}  {named,8}{kind}");
        }

        if (held.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("Held or blocked:");
            foreach (var measure in held)
            {
                output.WriteLine($"  {measure.Id} {measure.Version} ({measure.Published:yyyy-MM-dd}): {measure.Release.Verdict}");
                foreach (var finding in Changes(measure))
                {
                    output.WriteLine($"    {finding.Rule}: {finding.Message}");
                }
            }
        }

        WriteList("Skipped as too large:", skipped);
        WriteList("Could not be read:", failures);
    }

    static IEnumerable<Finding> Changes(PackageMeasure measure) =>
        measure
            .Release
            .Findings
            .Where(_ => !_.IsNote && !standing.Contains(_.Rule));

    static string Percent(int part, int whole) =>
        whole == 0 ? "0%" : $"{100.0 * part / whole:0.0}%";

    void WriteList(string title, IReadOnlyCollection<string> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        output.WriteLine();
        output.WriteLine(title);
        foreach (var line in lines.Order(StringComparer.OrdinalIgnoreCase))
        {
            output.WriteLine($"  {line}");
        }
    }
}
