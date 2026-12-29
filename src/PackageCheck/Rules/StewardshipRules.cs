namespace PackageCheck;

/// <summary>
/// Asks whether anything the package needs is being left undone. A package with nothing outstanding is
/// Stable however long ago it last released: being finished is not a fault.
/// </summary>
static class StewardshipRules
{
    static readonly TimeSpan active = TimeSpan.FromDays(730);
    static readonly TimeSpan stalled = TimeSpan.FromDays(180);

    /// <summary>
    /// The version that speaks for the package as it is now: the one its publisher marked as the latest,
    /// where the feed has such a mark. Otherwise the highest listed stable one, or the highest listed one
    /// when none is stable. Null when every version is unlisted.
    /// </summary>
    public static VersionInfo? Latest(IReadOnlyList<VersionInfo> versions)
    {
        var listed = versions
            .Where(_ => _.Listed)
            .OrderBy(_ => NuGetVersion.Parse(_.Version))
            .ToList();
        if (listed.FirstOrDefault(_ => _.IsLatest) is { } marked)
        {
            return marked;
        }

        return listed.LastOrDefault(_ => !NuGetVersion.Parse(_.Version).IsPrerelease) ?? listed.LastOrDefault();
    }

    /// <param name="versions">Every version the feed has.</param>
    /// <param name="now">The time the question is asked.</param>
    /// <param name="repository">The source repository the latest version names.</param>
    /// <param name="state">What its host says about that repository. Null when it was not asked.</param>
    public static Stewardship Evaluate(
        IReadOnlyList<VersionInfo> versions,
        DateTimeOffset now,
        string? repository = null,
        RepositoryState? state = null)
    {
        var latest = Latest(versions);
        if (latest == null)
        {
            return new(StewardshipState.Ended, [new("PC301", "every version has been unlisted")]);
        }

        if (latest.Deprecation != null)
        {
            return new(StewardshipState.Ended, [new("PC302", $"the latest version is deprecated ({latest.Deprecation})")]);
        }

        // Archiving is the owner saying, in so many words, that no more work will be done there
        if (state is { Public: true, Archived: true })
        {
            return new(StewardshipState.Ended, [new("PC305", $"the source repository of the latest version is archived: {repository}")]);
        }

        if (latest.Advisories.Count > 0)
        {
            var worst = ExposureRules.Worst(latest.Advisories);
            if (latest.Published is { } published && now - published > stalled)
            {
                return new(
                    StewardshipState.Stalled,
                    [new("PC304", $"the latest version has a known {worst} advisory and is more than six months old")]);
            }

            return new(
                StewardshipState.AtRisk,
                [new("PC303", $"the latest version has a known {worst} advisory and no fixed release yet")]);
        }

        if (state is { Public: false })
        {
            return new(
                StewardshipState.AtRisk,
                [new("PC306", $"the source repository the latest version names is not public or no longer exists: {repository}")]);
        }

        var lastRelease = versions
            .Where(_ => _.Listed)
            .Max(_ => _.Published);
        if (lastRelease is { } last && now - last <= active)
        {
            return new(StewardshipState.Active, []);
        }

        return new(StewardshipState.Stable, []);
    }

    /// <summary>
    /// How much attention a state calls for. Higher is worse.
    /// </summary>
    public static int Rank(StewardshipState state) =>
        state switch
        {
            StewardshipState.Active => 0,
            StewardshipState.Stable => 0,
            StewardshipState.AtRisk => 1,
            StewardshipState.Stalled => 2,
            StewardshipState.Ended => 3,
            _ => 1
        };
}
