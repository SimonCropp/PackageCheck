/// <summary>
/// Things that must stay true of any measure, whatever the rules become. Each one is a way an existing
/// package score goes wrong.
/// </summary>
public class InvariantTests
{
    static readonly DateTimeOffset now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    const string source =
        """
        using System.IO;
        using System.Net.Http;
        public class Widget
        {
            public string Fetch() => new HttpClient().GetStringAsync("https://example.com").Result;
            public string Read(string path) => File.ReadAllText(path);
        }
        """;

    static async Task<string> Measure(byte[] package)
    {
        var feed = new FakeFeed().Add("Acme.Widget", "1.0.0", now.AddDays(-30), package);
        var measure = await new PackageChecker(feed, null, new FixedTime(now)).Check("Acme.Widget", "1.0.0");
        return SnapshotRenderer.Render([measure]);
    }

    // Shipping the same assembly for more target frameworks is not more risk
    [Test]
    public async Task TargetingMoreFrameworksChangesNothing()
    {
        var assembly = Compiler.Compile(source);
        var one = PackageFactory.Create(
            "Acme.Widget",
            "1.0.0",
            PackageFactory.SourceMetadata,
            ("lib/net8.0/Acme.Widget.dll", assembly));
        var four = PackageFactory.Create(
            "Acme.Widget",
            "1.0.0",
            PackageFactory.SourceMetadata,
            ("lib/net462/Acme.Widget.dll", assembly),
            ("lib/netstandard2.0/Acme.Widget.dll", assembly),
            ("lib/net8.0/Acme.Widget.dll", assembly),
            ("lib/net10.0/Acme.Widget.dll", assembly));

        await Assert.That(await Measure(four)).IsEqualTo(await Measure(one));
    }

    // A reference assembly holds signatures and no code, so it can do nothing
    [Test]
    public async Task ReferenceAssembliesHaveNoCapabilities()
    {
        var reference = Compiler.CompileReference(source);
        var package = PackageFactory.Create(
            "Acme.Widget",
            "1.0.0",
            PackageFactory.SourceMetadata,
            ("ref/net8.0/Acme.Widget.dll", reference),
            ("lib/net8.0/Acme.Widget.dll", reference),
            ("build/net8.0/ref/Acme.Widget.dll", reference));

        var facts = await PackageFactory.Inspect(package);

        await Assert.That(facts.RuntimeCapabilities.Count).IsEqualTo(0);
        await Assert.That(facts.ToolCapabilities.Count).IsEqualTo(0);
    }

    // What the readme says, or whether there is one, is not a measure of the package
    [Test]
    public async Task TheReadmeChangesNothing()
    {
        var assembly = Compiler.Compile(source);
        var none = PackageFactory.Create(
            "Acme.Widget",
            "1.0.0",
            PackageFactory.SourceMetadata,
            ("lib/net8.0/Acme.Widget.dll", assembly));
        var readme = string.Concat(Enumerable.Repeat("A very thorough readme.\n", 500));
        var thorough = PackageFactory.Create(
            "Acme.Widget",
            "1.0.0",
            $"{PackageFactory.SourceMetadata}<readme>readme.md</readme>",
            ("lib/net8.0/Acme.Widget.dll", assembly),
            ("readme.md", PackageFactory.Text(readme)));

        await Assert.That(await Measure(thorough)).IsEqualTo(await Measure(none));
    }

    // How often a package releases says nothing about whether it is looked after
    [Test]
    public async Task ReleasingOftenIsNotBetterThanBeingFinished()
    {
        var finished = StewardshipRules.Evaluate([new("1.0.0", now.AddYears(-8), true)], now);
        var weekly = StewardshipRules.Evaluate(
            Enumerable
                .Range(0, 100)
                .Select(_ => new VersionInfo($"1.0.{_}", now.AddDays(-7 * (100 - _)), true))
                .ToList(),
            now);

        await Assert.That(StewardshipRules.Rank(finished.State)).IsEqualTo(StewardshipRules.Rank(weekly.State));
        await Assert.That(finished.Findings.Count).IsEqualTo(0);
    }

    [Test]
    public async Task DeprecatedRanksBelowFinished()
    {
        var finished = StewardshipRules.Evaluate([new("1.0.0", now.AddYears(-8), true)], now);
        var deprecated = StewardshipRules.Evaluate(
            [
                new("1.0.0", now.AddDays(-10), true)
                {
                    Deprecation = "Legacy"
                }
            ],
            now);

        await Assert.That(StewardshipRules.Rank(deprecated.State)).IsGreaterThan(StewardshipRules.Rank(finished.State));
    }

    // What cannot be known is reported as unknown, never as the best answer or the worst
    [Test]
    public async Task APackageOnNoFeedIsUnknown()
    {
        var measure = await new PackageChecker(new FakeFeed(), null, new FixedTime(now)).Check("Acme.Private", "1.0.0");

        await Assert.That(measure.Release.Verdict).IsEqualTo(ReleaseVerdict.Unknown);
        await Assert.That(measure.Integrity.Level).IsEqualTo(IntegrityLevel.Unknown);
        await Assert.That(measure.Stewardship.State).IsEqualTo(StewardshipState.Unknown);
        await Assert.That(measure.Exposure.Level).IsEqualTo(ExposureLevel.Unknown);
        await Assert.That(measure.NeedsAttention()).IsTrue();
    }

    // Being able to use the network is a fact about a package, not a mark against it
    [Test]
    public async Task ACapabilityIsNotAFinding()
    {
        var package = PackageFactory.Create(
            "Acme.Widget",
            "1.0.0",
            PackageFactory.SourceMetadata,
            ("lib/net8.0/Acme.Widget.dll", Compiler.Compile(source)));
        var feed = new FakeFeed().Add("Acme.Widget", "1.0.0", now.AddDays(-30), package);

        var measure = await new PackageChecker(feed, null, new FixedTime(now)).Check("Acme.Widget", "1.0.0");

        await Assert.That(string.Join(", ", measure.Facts!.RuntimeCapabilities)).IsEqualTo("Network, FileSystem");
        await Assert.That(measure.Release.Verdict).IsEqualTo(ReleaseVerdict.Pass);
        await Assert.That(measure.NeedsAttention()).IsFalse();
    }
}
