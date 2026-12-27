public class IdRulesTests
{
    static readonly DateTimeOffset now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    // Each of these has a Cyrillic or Armenian letter standing in for a Latin one
    const string cyrillic = "Anotar.S\u0435rilog.Fody";
    const string armenian = "Newtonsoft.Js\u0585n";

    [Test]
    [Arguments("Newtonsoft.Json")]
    [Arguments("Über.Tool_2-x")]
    [Arguments("数据.Core")]
    [Arguments("Данные")]
    public async Task OrdinaryIds(string id) =>
        await Assert.That(IdRules.Evaluate(id)).IsNull();

    [Test]
    public Task MixedAlphabets() =>
        Verify(
            new
            {
                cyrillic = IdRules.Evaluate(cyrillic),
                armenian = IdRules.Evaluate(armenian)
            });

    [Test]
    public async Task MixedAlphabetsBlockARelease()
    {
        var package = PackageFactory.Create(
            cyrillic,
            "1.0.0",
            PackageFactory.SourceMetadata,
            ("lib/net8.0/Widget.dll", Compiler.Compile("public class Widget;")));
        var feed = new FakeFeed().Add(cyrillic, "1.0.0", now.AddDays(-30), package);

        var measure = await new PackageChecker(feed, null, new FixedTime(now)).Check(cyrillic, "1.0.0");

        await Assert.That(measure.Release.Verdict).IsEqualTo(ReleaseVerdict.Block);
    }

    // Packages found to be malicious are deleted from the feed, and a project can still be asking for one
    [Test]
    public async Task MixedAlphabetsBlockAPackageThatIsGone()
    {
        var measure = await new PackageChecker(new FakeFeed(), null, new FixedTime(now)).Check(cyrillic, "1.0.0");

        await Verify(measure.Release);
    }
}
