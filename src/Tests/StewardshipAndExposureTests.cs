public class StewardshipAndExposureTests
{
    static readonly DateTimeOffset now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    static readonly Advisory high = new("https://github.com/advisories/GHSA-aaaa-bbbb-cccc", ExposureLevel.High);
    static readonly Advisory low = new("https://github.com/advisories/GHSA-dddd-eeee-ffff", ExposureLevel.Low);

    static VersionInfo Version(string version, int daysAgo, params Advisory[] advisories) =>
        new(version, now.AddDays(-daysAgo), true)
        {
            Advisories = advisories
        };

    [Test]
    public async Task ReleasedRecently()
    {
        var stewardship = StewardshipRules.Evaluate([Version("1.0.0", 900), Version("1.1.0", 30)], now);
        await Assert.That(stewardship.State).IsEqualTo(StewardshipState.Active);
    }

    [Test]
    public async Task FinishedYearsAgoWithNothingOutstanding()
    {
        var stewardship = StewardshipRules.Evaluate([Version("1.0.0", 3000), Version("1.0.1", 2500)], now);
        await Assert.That(stewardship.State).IsEqualTo(StewardshipState.Stable);
        await Assert.That(stewardship.Findings.Count).IsEqualTo(0);
    }

    [Test]
    public Task LatestVersionDeprecated()
    {
        var latest = Version("1.1.0", 30) with
        {
            Deprecation = "Legacy; use Acme.Widget2 instead"
        };
        return Verify(StewardshipRules.Evaluate([Version("1.0.0", 900), latest], now));
    }

    [Test]
    public Task EveryVersionUnlisted() =>
        Verify(StewardshipRules.Evaluate([new("1.0.0", null, false)], now));

    [Test]
    public Task AdvisoryOpenInRecentLatestVersion() =>
        Verify(StewardshipRules.Evaluate([Version("1.0.0", 900), Version("1.1.0", 30, high)], now));

    [Test]
    public Task AdvisoryOpenInOldLatestVersion() =>
        Verify(StewardshipRules.Evaluate([Version("1.0.0", 900), Version("1.1.0", 400, high)], now));

    // An advisory in an old version that a later release fixed is exposure for those on the old version,
    // not a sign the package is neglected
    [Test]
    public async Task AdvisoryFixedInLatestVersion()
    {
        var stewardship = StewardshipRules.Evaluate([Version("1.0.0", 900, high), Version("1.1.0", 30)], now);
        await Assert.That(stewardship.State).IsEqualTo(StewardshipState.Active);
    }

    [Test]
    public async Task NoAdvisories()
    {
        VersionInfo[] versions = [Version("1.0.0", 900), Version("1.1.0", 30)];
        var exposure = ExposureRules.Evaluate(versions[0], versions);
        await Assert.That(exposure.Level).IsEqualTo(ExposureLevel.None);
    }

    [Test]
    public Task AdvisoriesWithFixAvailable()
    {
        VersionInfo[] versions =
        [
            Version("1.0.0", 900, low, high),
            Version("1.0.1", 800, low),
            Version("1.1.0-beta.1", 100),
            Version("1.1.0", 30)
        ];
        return Verify(ExposureRules.Evaluate(versions[0], versions));
    }

    [Test]
    public Task AdvisoriesWithNoFix()
    {
        VersionInfo[] versions = [Version("1.0.0", 900, high), Version("1.1.0", 30, high)];
        return Verify(ExposureRules.Evaluate(versions[1], versions));
    }

    [Test]
    public Task VersionNotOnFeed() =>
        Verify(ExposureRules.Evaluate(null, [Version("1.0.0", 900)]));
}
