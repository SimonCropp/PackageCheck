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

    static PackageMeasure FromNpm(string id, NpmFacts npm, params Capability[] install)
    {
        var measure = Measure(id, "1.0.0");
        return measure with
        {
            Ecosystem = Ecosystem.Npm,
            Facts = measure.Facts! with
            {
                Dependencies = ["react"],
                RuntimeCapabilities = [Capability.AssemblyLoading],
                BuildHooks = install.Length == 0 ? [] : [BuildHook.PostInstall],
                BuildActions = install.Length == 0 ? [] : [BuildAction.RunsCommands],
                ToolCapabilities = install,
                Npm = npm
            }
        };
    }

    static PackageMeasure[] NpmSample() =>
    [
        // Two packages to npm, and one to everything that ignores case
        FromNpm("jQuery", new()),
        FromNpm("jquery", new()
        {
            UnreadCode = true
        }),
        FromNpm(
            "@acme/widget",
            new()
            {
                TrustedPublisher = "GitHub Actions",
                OutsideDependencies = ["from-git (from https://github.com/acme/from-git)"]
            },
            Capability.Network)
    ];

    [Test]
    public Task RenderNpm() =>
        Verify(SnapshotRenderer.Render(NpmSample()), "md");

    [Test]
    public Task RenderBothKinds()
    {
        var usedBy = new Dictionary<string, IReadOnlyList<string>>(EcosystemText.TitleComparer)
        {
            // The same name, and nothing to do with each other
            ["jQuery"] = ["Alpha"],
            ["npm: jQuery"] = ["Beta"],
            ["npm: jquery"] = ["Gamma"]
        };
        return Verify(SnapshotRenderer.Render([.. NpmSample(), Measure("jQuery", "3.7.1")], usedBy), "md");
    }

    [Test]
    public Task DescribeNpmChanges()
    {
        var before = SnapshotRenderer.Render([FromNpm("jquery", new()), Measure("Acme.Widget", "1.0.0")]);
        var after = SnapshotRenderer.Render(NpmSample());
        return Verify(
            new
            {
                first = SnapshotDiff.Describe(null, after),
                changes = SnapshotDiff.Describe(before, after)
            });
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

    static bool Eased(PackageMeasure[] before, PackageMeasure[] after) =>
        SnapshotDiff.Eased(SnapshotRenderer.Render(before), SnapshotRenderer.Render(after));

    static bool Eased(PackageMeasure before, PackageMeasure after) =>
        Eased([Measure("Acme.Widget", "1.2.0"), before], [Measure("Acme.Widget", "1.2.0"), after]);

    // A finding that has gone away leaves nothing to look at, and is the one difference a run does
    // not fail for. Anything that is new, or that says something else than before, is not that.
    [Test]
    public Task FindingsThatHaveGoneAway()
    {
        var ownerAdded = new Finding("PC101", "owner added since 3.0.0: newcomer");
        var buildCode = new Finding("PC111", "build-time code added since 3.0.0: analyzers");
        var passing = Measure("Acme.Gadget", "3.0.2");
        var held = Measure("Acme.Gadget", "3.0.1", ReleaseVerdict.Hold, ownerAdded, buildCode);
        var heldForOne = Measure("Acme.Gadget", "3.0.1", ReleaseVerdict.Hold, ownerAdded);
        var heldForAnother = Measure("Acme.Gadget", "3.0.1", ReleaseVerdict.Hold, buildCode);
        var exposed = passing with
        {
            Exposure = new(
                ExposureLevel.High,
                [
                    new("PC401", "High: https://github.com/advisories/GHSA-aaaa-bbbb-cccc"),
                    new("PC402", "first later version without known advisories: 3.0.2")
                ])
        };
        var noSymbols = passing with
        {
            Integrity = new(IntegrityLevel.Declared, [new("PC203", "no symbols are published")])
        };
        var sourceGone = passing with
        {
            Stewardship = new(StewardshipState.AtRisk, [new("PC306", "the source repository the latest version names is not public or no longer exists: https://github.com/acme/acme.gadget")])
        };
        var stable = passing with
        {
            Stewardship = new(StewardshipState.Stable, [])
        };
        var unread = new PackageMeasure(
            "Acme.Gadget",
            "3.0.1",
            new(ReleaseVerdict.Unknown, null, [new("PC001", "the package is not on nuget.org")]),
            new(IntegrityLevel.Unknown, [new("PC200", "the package could not be read")]),
            new(StewardshipState.Unknown, [new("PC001", "the package is not on nuget.org")]),
            new(ExposureLevel.Unknown, [new("PC001", "the package is not on nuget.org")]));
        var read = unread with
        {
            Release = new(ReleaseVerdict.Pass, null, []),
            Integrity = new(IntegrityLevel.SourceLinked, []),
            Stewardship = new(StewardshipState.Active, []),
            Exposure = new(ExposureLevel.None, [])
        };
        var widget = Measure("Acme.Widget", "1.2.0");

        return Verify(
            new
            {
                gone = new
                {
                    aHoldThatNowPasses = Eased(held, passing),
                    oneFindingOfTwo = Eased(held, heldForOne),
                    anAdvisoryFixed = Eased(exposed, passing),
                    symbolsNowPublished = Eased(noSymbols, passing),
                    aRepositoryThatIsBack = Eased(sourceGone, passing),
                    inTwoPackagesAtOnce = Eased([held, Measure("Acme.Widget", "1.2.0", ReleaseVerdict.Hold, ownerAdded)], [passing, widget])
                },
                notThat = new
                {
                    nothingDiffers = Eased(held, held),
                    aFindingThatIsNew = Eased(passing, held),
                    oneFindingInPlaceOfAnother = Eased(heldForOne, heldForAnother),
                    aFindingReworded = Eased(heldForOne, Measure("Acme.Gadget", "3.0.1", ReleaseVerdict.Hold, new Finding("PC101", "owner added since 3.0.0: newcomer, another"))),
                    aFactThatChangedAsWell = Eased(held, passing with { Facts = passing.Facts! with { Dependencies = [] } }),
                    anAnswerThatIsNoBetter = Eased(stable, passing),
                    anAnswerThatWasUnknown = Eased(unread, read),
                    anotherPackageThatReallyChanged = Eased([held, widget], [passing, Measure("Acme.Widget", "1.2.0", ReleaseVerdict.Hold, ownerAdded)]),
                    aPackageNoLongerUsed = Eased([held, widget], [passing]),
                    aPackageNewlyUsed = Eased([held], [passing, widget])
                }
            });
    }

    // Told apart from other differences, and otherwise handled like one: the new text is kept beside
    // the verified file, which only accepting changes
    [Test]
    public async Task AFindingThatHasGoneAwayIsItsOwnOutcome()
    {
        using var directory = new TempDirectory();
        var verified = Path.Combine(directory.Path, SnapshotStore.DefaultFileName);
        var received = Path.Combine(directory.Path, "packagecheck.received.md");
        var held = SnapshotRenderer.Render([Measure("Acme.Gadget", "3.0.1", ReleaseVerdict.Hold, new Finding("PC101", "owner added since 3.0.0: newcomer"))]);
        var passing = SnapshotRenderer.Render([Measure("Acme.Gadget", "3.0.2")]);
        await SnapshotStore.Compare(verified, held, true);

        var eased = await SnapshotStore.Compare(verified, passing, false);
        await Assert.That(eased.Outcome).IsEqualTo(SnapshotOutcome.Eased);
        await Assert.That(await File.ReadAllTextAsync(received)).IsEqualTo(passing);
        await Assert.That(await File.ReadAllTextAsync(verified)).IsEqualTo(held);

        var accepted = await SnapshotStore.Compare(verified, passing, true);
        await Assert.That(accepted.Outcome).IsEqualTo(SnapshotOutcome.Accepted);
        await Assert.That(File.Exists(received)).IsFalse();

        await Verify(eased.Changes);
    }

    [Test]
    public async Task ReceivedPath()
    {
        var path = SnapshotStore.ReceivedPathFor(Path.Combine("repo", "packagecheck.verified.md"));
        await Assert.That(path).IsEqualTo(Path.Combine("repo", "packagecheck.received.md"));
    }
}
