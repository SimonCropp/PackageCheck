namespace PackageCheck;

/// <summary>
/// Reports the advisories that affect the version in use, and whether a release without them exists.
/// </summary>
static class ExposureRules
{
    public static Exposure Evaluate(VersionInfo? current, IReadOnlyList<VersionInfo> versions, Ecosystem ecosystem = Ecosystem.NuGet)
    {
        if (current == null)
        {
            return new(ExposureLevel.Unknown, [new("PC400", $"this version is not on {ecosystem.Registry()}, so its advisories are not known")]);
        }

        if (current.Advisories.Count == 0)
        {
            return new(ExposureLevel.None, []);
        }

        var findings = current
            .Advisories
            .OrderByDescending(_ => Rank(_.Severity))
            .ThenBy(_ => _.Url, StringComparer.Ordinal)
            .Select(_ => new Finding("PC401", $"{_.Severity}: {_.Url}"))
            .ToList();

        var version = NuGetVersion.Parse(current.Version);
        var clean = versions
            .Where(_ => _ is
            {
                Listed: true, Advisories.Count: 0
            })
            .Select(_ => NuGetVersion.Parse(_.Version))
            .Where(_ => _ > version && (version.IsPrerelease || !_.IsPrerelease))
            .Order()
            .FirstOrDefault();
        findings.Add(
            clean == null
                ? new("PC403", "no later version without known advisories has been released")
                : new("PC402", $"first later version without known advisories: {clean.ToNormalizedString()}"));

        return new(Worst(current.Advisories), findings);
    }

    public static ExposureLevel Worst(IReadOnlyList<Advisory> advisories) =>
        advisories
            .Select(_ => _.Severity)
            .OrderByDescending(Rank)
            .First();

    // An advisory of unknown severity is treated as worse than a low one, not better
    static int Rank(ExposureLevel level) =>
        level switch
        {
            ExposureLevel.None => 0,
            ExposureLevel.Low => 1,
            ExposureLevel.Unknown => 2,
            ExposureLevel.Moderate => 3,
            ExposureLevel.High => 4,
            ExposureLevel.Critical => 5,
            _ => 2
        };
}
