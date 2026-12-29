/// <summary>
/// Where an npm package is judged differently from a NuGet one, or on something a NuGet one does not have.
/// </summary>
public class NpmRulesTests
{
    static readonly DateTimeOffset released = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    static PackageFacts Facts(string version, NpmFacts? npm = null) =>
        new()
        {
            Id = "acme-widget",
            Version = version,
            Owners = ["acme"],
            Repository = "https://github.com/acme/widget",
            Commit = PackageFactory.Commit,
            Npm = npm ?? new NpmFacts()
        };

    static ReleaseCheck Evaluate(PackageFacts previous, PackageFacts current, params NewDependency[] newDependencies) =>
        ReleaseRules.Evaluate(
            new(current.Version)
            {
                Ecosystem = Ecosystem.Npm,
                Id = current.Id,
                Current = new(current.Version, released, true),
                Previous = new(previous.Version, released.AddDays(-60), true),
                Facts = current,
                PreviousFacts = previous,
                NewDependencies = newDependencies
            });

    static readonly NpmFacts trusted = new()
    {
        TrustedPublisher = "GitHub Actions",
        Provenance = new("https://github.com/acme/widget", PackageFactory.Commit, true)
    };

    // What a takeover with a stolen token looks like: the build service that always published did not, and
    // something new comes along with the package
    [Test]
    public Task PublishedAroundTheTrustedPublisher() =>
        Verify(Evaluate(Facts("1.14.0", trusted), Facts("1.14.1"), new NewDependency("plain-widget", true, released.AddDays(-1))));

    [Test]
    public Task TrustedPublisherChanged() =>
        Verify(Evaluate(Facts("1.0.0", trusted), Facts("1.0.1", trusted with
        {
            TrustedPublisher = "GitLab CI/CD"
        })));

    // Taking up trusted publishing is not a change to be wary of
    [Test]
    public Task TrustedPublisherAdded() =>
        Verify(Evaluate(Facts("1.0.0"), Facts("1.0.1", trusted)));

    [Test]
    public Task InstallScriptAdded()
    {
        var current = Facts("1.0.1") with
        {
            BuildHooks = [BuildHook.PostInstall],
            BuildActions = [BuildAction.DownloadsFiles],
            ToolCapabilities = [Capability.Network, Capability.AssemblyLoading],
            RuntimeCapabilities = [Capability.AssemblyLoading, Capability.CodeGeneration]
        };
        return Verify(Evaluate(Facts("1.0.0"), current));
    }

    // A package with native code has a package of its own for each platform
    [Test]
    public async Task NewDependencies()
    {
        static NewDependency Young(string id) =>
            new(id, true, released.AddDays(-2));

        await Verify(
            new
            {
                few = Evaluate(Facts("1.0.0"), Facts("2.0.0"), Young("b"), Young("a")).Findings,
                many = Evaluate(Facts("1.0.0"), Facts("2.0.0"), Young("d"), Young("c"), Young("b"), Young("a"), Young("e")).Findings,
                notOnNpm = Evaluate(Facts("1.0.0"), Facts("2.0.0"), new NewDependency("gone", false, null)).Findings,
                fromElsewhere = Evaluate(
                        Facts("1.0.0", new()
                        {
                            OutsideDependencies = ["old (from https://github.com/acme/old)"]
                        }),
                        Facts("1.0.1", new()
                        {
                            OutsideDependencies = ["new (from https://github.com/acme/new)", "old (from https://github.com/acme/old)"]
                        }))
                    .Findings
            });
    }

    // A package that splits off a part for each platform has them published by whoever published it before. An
    // owner added in the same release had no part in that, and nothing else is let off.
    [Test]
    public async Task YoungDependencyFromAnOwner()
    {
        var before = Facts("1.0.0");
        var ownerAdded = Facts("1.0.1") with
        {
            Owners = ["acme", "newcomer"]
        };
        var fromOwner = new NewDependency("widget-win32", true, released.AddDays(-2))
        {
            FromOwner = true
        };
        var fromAnother = new NewDependency("widget-linux", true, released.AddDays(-2));

        static string Describe(ReleaseCheck check) =>
            $"{check.Verdict}: {string.Join(", ", check.Findings.Select(_ => _.Rule))}";

        await Verify(
            new
            {
                ownerAdded = Describe(Evaluate(before, ownerAdded, fromOwner)),
                ownerAddedAndOneFromAnother = Describe(Evaluate(before, ownerAdded, fromOwner, fromAnother)),
                ownerAddedAndItRunsOnInstalling = Describe(Evaluate(before, ownerAdded, fromOwner with
                {
                    Code = new([BuildHook.PostInstall], [], [])
                })),
                ownerAddedAndInstallScript = Describe(Evaluate(
                    before,
                    ownerAdded with
                    {
                        BuildHooks = [BuildHook.PostInstall]
                    },
                    fromOwner)),
                ownerReplaced = Describe(Evaluate(
                    before,
                    ownerAdded with
                    {
                        Owners = ["newcomer"]
                    },
                    fromOwner)),
                repositoryChanged = Describe(Evaluate(
                    before,
                    ownerAdded with
                    {
                        Repository = "https://github.com/newcomer/widget"
                    },
                    fromOwner)),
                aroundTheTrustedPublisher = Describe(Evaluate(Facts("1.0.0", trusted), Facts("1.0.1"), fromOwner)),
                nothingElse = Describe(Evaluate(before, Facts("1.0.1"), fromOwner))
            });
    }

    // The names npm would not have now are still there, and nothing reserves the start of one
    [Test]
    public async Task NamesThatClaimNothing()
    {
        var facts = Facts("1.0.0") with
        {
            Id = "microsoft.widget"
        };
        await Assert.That(Evaluate(facts, facts).Verdict).IsEqualTo(ReleaseVerdict.Pass);
    }

    [Test]
    public async Task Integrity()
    {
        static string Evaluate(PackageFacts? facts, bool? found = true)
        {
            var check = found == null ? new SourceCheck(new(false, false), false) : new SourceCheck(new(true, false), found.Value);
            var integrity = IntegrityRules.Evaluate(facts, check);
            return $"{integrity.Level}: {string.Join(", ", integrity.Findings.Select(_ => $"{_.Rule} {_.Message}"))}";
        }

        await Verify(
            new
            {
                attested = Evaluate(Facts("1.0.0", trusted)),
                attestedAndGone = Evaluate(Facts("1.0.0", trusted), null),
                attestedAndNotThere = Evaluate(Facts("1.0.0", trusted), false),
                forAnotherRepository = Evaluate(Facts("1.0.0", new()
                {
                    Provenance = new("https://github.com/mallory/widget", PackageFactory.Commit, true)
                })),
                saysNothing = Evaluate(Facts("1.0.0", new()
                {
                    Provenance = new(null, null, true)
                })),
                withoutProvenance = Evaluate(Facts("1.0.0")),
                withoutCommit = Evaluate(Facts("1.0.0") with
                {
                    Commit = null
                }),
                withoutRepository = Evaluate(Facts("1.0.0") with
                {
                    Repository = null
                })
            });
    }

    // The publisher says which version is the current one, and it need not be the highest
    [Test]
    public async Task TheLatestIsWhatThePublisherSays()
    {
        var versions = new List<VersionInfo>
        {
            new("4.0.0", released, true)
            {
                IsLatest = true
            },
            new("5.0.0", released, true)
            {
                Deprecation = "published by mistake"
            }
        };
        await Assert.That(StewardshipRules.Latest(versions)!.Version).IsEqualTo("4.0.0");
        await Assert.That(StewardshipRules.Evaluate(versions, released).State).IsEqualTo(StewardshipState.Active);
    }
}
