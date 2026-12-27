public class SnapshotTests
{
    static PackageMeasure Measure(string id, string version, ReleaseVerdict verdict = ReleaseVerdict.Pass, params Finding[] releaseFindings) =>
        new(
            id,
            version,
            new(verdict, null, releaseFindings),
            new(IntegrityLevel.SourceLinked, []),
            new(StewardshipState.Active, []),
            new(ExposureLevel.None, []))
        {
            Facts = new()
            {
                Id = id,
                Version = version,
                License = "MIT",
                Repository = $"https://github.com/acme/{id.ToLowerInvariant()}",
                Owners = ["acme"],
                Dependencies = ["Acme.Core"],
                RuntimeCapabilities = [Capability.FileSystem]
            }
        };

    static PackageMeasure[] Sample() =>
    [
        Measure("Acme.Widget", "1.2.0"),
        Measure(
            "Acme.Gadget",
            "3.0.1",
            ReleaseVerdict.Hold,
            new("PC101", "owner added since 3.0.0: newcomer"),
            new("PC130", "new dependency since 3.0.0: Acme.Core")
            {
                IsNote = true
            }) with
        {
            Exposure = new(
                ExposureLevel.High,
                [
                    new("PC401", "High: https://github.com/advisories/GHSA-aaaa-bbbb-cccc"),
                    new("PC402", "first later version without known advisories: 3.0.2")
                ])
        },
        new(
            "Acme.Private",
            "1.0.0",
            new(ReleaseVerdict.Unknown, null, [new("PC001", "the package is not on nuget.org")]),
            new(IntegrityLevel.Unknown, [new("PC200", "the package could not be read")]),
            new(StewardshipState.Unknown, [new("PC001", "the package is not on nuget.org")]),
            new(ExposureLevel.Unknown, [new("PC001", "the package is not on nuget.org")]))
    ];

    [Test]
    public Task Render() =>
        Verify(SnapshotRenderer.Render(Sample()), "md");

    [Test]
    public Task RenderAcrossRepositories()
    {
        var usedBy = new Dictionary<string, IReadOnlyList<string>>
        {
            ["Acme.Widget"] = ["Alpha", "Beta"],
            ["Acme.Gadget"] = ["One", "Two", "Three", "Four", "Five", "Six"]
        };
        return Verify(SnapshotRenderer.Render(Sample(), usedBy), "md");
    }

    // A version number appears only when two versions of one package are in use and measure differently
    [Test]
    public Task RenderTwoVersionsOfOnePackage()
    {
        PackageMeasure[] measures =
        [
            Measure("Acme.Widget", "1.2.0"),
            Measure("Acme.Widget", "1.3.0"),
            Measure("Acme.Gadget", "3.0.0"),
            Measure("Acme.Gadget", "3.0.1", ReleaseVerdict.Hold, new Finding("PC101", "owner added since 3.0.0: newcomer"))
        ];
        return Verify(SnapshotRenderer.Render(measures), "md");
    }

    [Test]
    public async Task ABumpThatChangesNothingLeavesTheTextAlone()
    {
        var before = SnapshotRenderer.Render([Measure("Acme.Widget", "1.2.0")]);
        var after = SnapshotRenderer.Render([Measure("Acme.Widget", "1.2.1")]);

        await Assert.That(after).IsEqualTo(before);
    }

    [Test]
    public async Task CompareThenAccept()
    {
        using var directory = new TempDirectory();
        var verified = Path.Combine(directory.Path, SnapshotStore.DefaultFileName);
        var received = Path.Combine(directory.Path, "packagecheck.received.md");
        var first = SnapshotRenderer.Render([Measure("Acme.Widget", "1.2.0")]);

        var missing = await SnapshotStore.Compare(verified, first, false);
        await Assert.That(missing.Outcome).IsEqualTo(SnapshotOutcome.Differs);
        await Assert.That(File.Exists(received)).IsTrue();
        await Assert.That(File.Exists(verified)).IsFalse();

        var accepted = await SnapshotStore.Compare(verified, first, true);
        await Assert.That(accepted.Outcome).IsEqualTo(SnapshotOutcome.Accepted);
        await Assert.That(File.Exists(received)).IsFalse();

        // Line endings are not content: a checkout that converted them still matches
        await File.WriteAllTextAsync(verified, first.Replace("\n", "\r\n"));
        var same = await SnapshotStore.Compare(verified, first, false);
        await Assert.That(same.Outcome).IsEqualTo(SnapshotOutcome.Matches);

        var changed = SnapshotRenderer.Render(Sample());
        var differs = await SnapshotStore.Compare(verified, changed, false);
        await Assert.That(differs.Outcome).IsEqualTo(SnapshotOutcome.Differs);
        await Assert.That(await File.ReadAllTextAsync(received)).IsEqualTo(changed);
    }

    [Test]
    public Task DescribeChanges()
    {
        PackageMeasure[] before =
        [
            Measure("Acme.Widget", "1.2.0"),
            Measure("Acme.Gadget", "3.0.0"),
            Measure("Acme.Retired", "1.0.0")
        ];
        var after = Sample();

        return Verify(SnapshotDiff.Describe(SnapshotRenderer.Render(before), SnapshotRenderer.Render(after)));
    }

    [Test]
    public async Task ReceivedPath()
    {
        var path = SnapshotStore.ReceivedPathFor(Path.Combine("repo", "packagecheck.verified.md"));
        await Assert.That(path).IsEqualTo(Path.Combine("repo", "packagecheck.received.md"));
    }
}
