public class ReleaseRulesTests
{
    static readonly DateTimeOffset released = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    static PackageFacts Facts(string version) =>
        new()
        {
            Id = "Acme.Widget",
            Version = version,
            Owners = ["acme"],
            Repository = "https://github.com/acme/widget",
            Commit = PackageFactory.Commit
        };

    static ReleaseCheck Evaluate(PackageFacts previous, PackageFacts current, params NewDependency[] newDependencies) =>
        ReleaseRules.Evaluate(
            new(current.Version)
            {
                Current = new(current.Version, released, true),
                Previous = new(previous.Version, released.AddDays(-60), true),
                Facts = current,
                PreviousFacts = previous,
                NewDependencies = newDependencies
            });

    [Test]
    public Task NothingChanged() =>
        Verify(Evaluate(Facts("1.0.0"), Facts("1.0.1")));

    [Test]
    public Task OwnerAdded()
    {
        var current = Facts("1.0.1") with
        {
            Owners = ["acme", "newcomer"]
        };
        return Verify(Evaluate(Facts("1.0.0"), current));
    }

    [Test]
    public Task EveryOwnerReplaced()
    {
        var current = Facts("1.0.1") with
        {
            Owners = ["newcomer"]
        };
        return Verify(Evaluate(Facts("1.0.0"), current));
    }

    [Test]
    public Task OwnerRemoved()
    {
        var previous = Facts("1.0.0") with
        {
            Owners = ["acme", "founder"]
        };
        return Verify(Evaluate(previous, Facts("1.0.1")));
    }

    // The pattern of a hijacked release: someone new publishes, and the package starts running code at build time
    [Test]
    public Task OwnerAddedAndBuildCodeAdded()
    {
        var current = Facts("1.0.1") with
        {
            Owners = ["acme", "newcomer"],
            BuildHooks = [BuildHook.MsBuildFiles],
            BuildActions = [BuildAction.RunsCommands]
        };
        return Verify(Evaluate(Facts("1.0.0"), current));
    }

    [Test]
    public Task NetworkAddedInPatchRelease()
    {
        var current = Facts("1.0.1") with
        {
            RuntimeCapabilities = [Capability.Network, Capability.FileSystem]
        };
        return Verify(Evaluate(Facts("1.0.0"), current));
    }

    [Test]
    public Task NetworkAddedInMajorRelease()
    {
        var current = Facts("2.0.0") with
        {
            RuntimeCapabilities = [Capability.Network]
        };
        return Verify(Evaluate(Facts("1.0.0"), current));
    }

    // Having a capability is not held against a package. Only gaining one is.
    [Test]
    public Task CapabilityAlreadyPresent()
    {
        Capability[] capabilities = [Capability.Network, Capability.Processes, Capability.AssemblyLoading, Capability.NativeCalls];
        var previous = Facts("1.0.0") with
        {
            RuntimeCapabilities = capabilities
        };
        var current = Facts("1.0.1") with
        {
            RuntimeCapabilities = capabilities
        };
        return Verify(Evaluate(previous, current));
    }

    [Test]
    public Task AuthorSignatureDropped()
    {
        var previous = Facts("1.0.0") with
        {
            AuthorSigner = "Acme Ltd"
        };
        return Verify(Evaluate(previous, Facts("1.0.1")));
    }

    [Test]
    public Task RepositoryChanged()
    {
        var current = Facts("1.0.1") with
        {
            Repository = "https://github.com/someone-else/widget"
        };
        return Verify(Evaluate(Facts("1.0.0"), current));
    }

    [Test]
    public Task DependencyFirstPublishedDaysBefore()
    {
        var current = Facts("1.0.1") with
        {
            Dependencies = ["Acme.Flatmap"]
        };
        return Verify(Evaluate(Facts("1.0.0"), current, new NewDependency("Acme.Flatmap", true, released.AddDays(-5))));
    }

    [Test]
    public Task DependencyLongEstablished()
    {
        var current = Facts("1.0.1") with
        {
            Dependencies = ["Acme.Core"]
        };
        return Verify(Evaluate(Facts("1.0.0"), current, new NewDependency("Acme.Core", true, released.AddYears(-3))));
    }

    // However old it is, and as well as being new when it is that too
    [Test]
    public Task DependencyThatRunsCode()
    {
        var established = new NewDependency("Acme.Build", true, released.AddYears(-3))
        {
            // Of what the code can do, only what a hijacked release needs is said
            Code = new(
                [BuildHook.MsBuildFiles, BuildHook.MsBuildTasks],
                [BuildAction.RunsCommands],
                [Capability.Network, Capability.Processes, Capability.FileSystem])
        };
        var young = new NewDependency("Acme.Analyzers", true, released.AddDays(-5))
        {
            Code = new([BuildHook.Analyzers], [], [])
        };
        return Verify(Evaluate(Facts("1.0.0"), Facts("1.0.1"), established, young));
    }

    [Test]
    public Task OwnerAddedAndDependencyThatRunsCode()
    {
        var current = Facts("1.0.1") with
        {
            Owners = ["acme", "newcomer"]
        };
        var dependency = new NewDependency("Acme.Build", true, released.AddYears(-3))
        {
            Code = new([BuildHook.MsBuildFiles], [], [])
        };
        return Verify(Evaluate(Facts("1.0.0"), current, dependency));
    }

    [Test]
    public Task DependencyNotOnFeed()
    {
        var current = Facts("1.0.1") with
        {
            Dependencies = ["Acme.Internal"]
        };
        return Verify(Evaluate(Facts("1.0.0"), current, new NewDependency("Acme.Internal", false, null)));
    }

    [Test]
    public Task TraceabilityDropped()
    {
        var check = ReleaseRules.Evaluate(
            new("1.0.1")
            {
                Current = new("1.0.1", released, true),
                Previous = new("1.0.0", released.AddDays(-60), true),
                Facts = Facts("1.0.1"),
                PreviousFacts = Facts("1.0.0"),
                Integrity = IntegrityLevel.Declared,
                PreviousIntegrity = IntegrityLevel.SourceLinked
            });
        return Verify(check);
    }

    [Test]
    public Task VersionRemovedFromFeed()
    {
        var check = ReleaseRules.Evaluate(
            new("1.0.1")
            {
                Previous = new("1.0.0", released.AddDays(-60), true),
                Facts = Facts("1.0.1"),
                PreviousFacts = Facts("1.0.0")
            });
        return Verify(check);
    }

    [Test]
    public Task UnlistedAndDeprecated()
    {
        var check = ReleaseRules.Evaluate(
            new("1.0.1")
            {
                Current = new("1.0.1", null, false)
                {
                    Deprecation = "CriticalBugs; use Acme.Widget2 instead"
                },
                Previous = new("1.0.0", released.AddDays(-60), true),
                Facts = Facts("1.0.1"),
                PreviousFacts = Facts("1.0.0")
            });
        return Verify(check);
    }

    [Test]
    public Task FirstRelease()
    {
        var check = ReleaseRules.Evaluate(
            new("1.0.0")
            {
                Current = new("1.0.0", released, true),
                Facts = Facts("1.0.0")
            });
        return Verify(check);
    }

    [Test]
    public Task NameClaimsAPublisherThatDoesNotOwnIt()
    {
        var current = Facts("1.0.1") with
        {
            Id = "Microsoft.Acme.Widget"
        };
        return Verify(Evaluate(Facts("1.0.0"), current));
    }

    // PC106 has said whose name it is, and more exactly
    [Test]
    public async Task AClaimToBeMicrosoftIsSaidOnce()
    {
        var current = Facts("1.0.1") with
        {
            Id = "Microsoft.Acme.Widget"
        };
        var release = ReleaseRules.Evaluate(
            new(current.Version)
            {
                Current = new(current.Version, released, true),
                Previous = new("1.0.0", released.AddDays(-60), true),
                Facts = current,
                PreviousFacts = Facts("1.0.0"),
                Outsider = new("Microsoft.Acme", ["acme"])
            });

        await Assert.That(string.Join(", ", release.Findings.Select(_ => _.Rule))).IsEqualTo("PC106");
    }

    [Test]
    public async Task PreviousVersionSkipsPrereleaseAndUnlisted()
    {
        VersionInfo[] versions =
        [
            new("1.0.0", released, true),
            new("1.1.0", released, false),
            new("2.0.0-beta.1", released, true),
            new("2.0.0", released, true)
        ];

        await Assert.That(ReleaseRules.FindPrevious(versions, "2.0.0")?.Version).IsEqualTo("1.0.0");
        await Assert.That(ReleaseRules.FindPrevious(versions, "2.0.0-beta.1")?.Version).IsEqualTo("1.0.0");
        await Assert.That(ReleaseRules.FindPrevious(versions, "1.0.0")).IsNull();
    }

    // 8.0.22 is a lower version than 9.0.0 but came out a year after it, so it is not what 9.0.0 followed
    [Test]
    public async Task PreviousVersionWasOutAtTheTime()
    {
        VersionInfo[] versions =
        [
            new("8.0.0", released.AddDays(-730), true),
            new("8.0.11", released.AddDays(-366), true),
            new("8.0.22", released, true),
            new("9.0.0", released.AddDays(-365), true)
        ];

        await Assert.That(ReleaseRules.FindPrevious(versions, "9.0.0")?.Version).IsEqualTo("8.0.11");
        await Assert.That(ReleaseRules.FindPrevious(versions, "8.0.22")?.Version).IsEqualTo("8.0.11");
    }

    // The same repository written three ways is one repository
    [Test]
    public async Task RepositorySpelledDifferently()
    {
        var previous = Facts("1.0.0") with
        {
            Repository = RepositoryUrl.Normalize("git://github.com/acme/widget")
        };
        var current = Facts("1.0.1") with
        {
            Repository = RepositoryUrl.Normalize("https://github.com/acme/widget.git")
        };

        var check = Evaluate(previous, current);

        await Assert.That(check.Verdict).IsEqualTo(ReleaseVerdict.Pass);
    }
}
