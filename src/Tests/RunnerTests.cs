public class RunnerTests
{
    static readonly DateTimeOffset now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    const string quietSource = "public class Widget { public int Add(int left, int right) => left + right; }";

    const string networkSource =
        """
        using System.Net.Http;
        public class Widget
        {
            public string Fetch() => new HttpClient().GetStringAsync("https://example.com").Result;
        }
        """;

    static byte[] Package(string id, string version, string source, params (string Path, byte[] Content)[] extra)
    {
        (string Path, byte[] Content)[] files = [($"lib/net8.0/{id}.dll", Compiler.Compile(source, id)), .. extra];
        return PackageFactory.Create(id, version, PackageFactory.SourceMetadata, files);
    }

    // Acme.Widget is an ordinary package. Acme.Gadget gains network access in a patch release.
    // Acme.Private is on no feed.
    static FakeFeed Feed() =>
        new FakeFeed()
            .Add("Acme.Widget", "1.0.0", now.AddDays(-400), Package("Acme.Widget", "1.0.0", quietSource))
            .Add("Acme.Widget", "1.1.0", now.AddDays(-200), Package("Acme.Widget", "1.1.0", quietSource))
            .Add("Acme.Gadget", "3.0.0", now.AddDays(-90), Package("Acme.Gadget", "3.0.0", quietSource))
            .Add("Acme.Gadget", "3.0.1", now.AddDays(-2), Package("Acme.Gadget", "3.0.1", networkSource));

    static void AddRepository(TempDirectory directory, string name, string packages)
    {
        directory.AddRepository(name);
        directory.Write(
            $"{name}/src/Directory.Packages.props",
            $"""
             <Project>
               <ItemGroup>
             {packages}
               </ItemGroup>
             </Project>
             """);
    }

    record RunResult(int Exit, string Output);

    static async Task<RunResult> Run(
        TempDirectory directory,
        FakeFeed feed,
        Options options,
        ISourceHost? host = null,
        IMalwareList? malware = null,
        FactsCache? cache = null,
        IOwnerSearch? ownerSearch = null,
        IReadOnlyList<PackageSource>? more = null,
        Cancel cancel = default)
    {
        var output = new StringWriter();
        var time = new FixedTime(now);
        var source = new PackageSource(feed, malware, _ => new MalwareOwners(_, feed, cache?.Directory, time), ownerSearch);
        var runner = new Runner([source, .. more ?? []], cache, output, time, host);
        var exit = await runner.Run(
            options with
            {
                Paths = [directory.Path]
            },
            cancel);
        return new(exit, output.ToString().Replace(directory.Path, "{root}").Replace('\\', '/'));
    }

    [Test]
    public async Task SnapshotPerRepository()
    {
        using var directory = new TempDirectory();
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Widget" Version="1.1.0" />""");
        AddRepository(
            directory,
            "Beta",
            """
            <PackageVersion Include="Acme.Widget" Version="1.1.0" />
            <PackageVersion Include="Acme.Gadget" Version="3.0.1" />
            <PackageVersion Include="Acme.Private" Version="1.0.0" />
            """);
        var feed = Feed();

        var first = await Run(directory, feed, new());
        var accepted = await Run(directory, feed, new() { Accept = true });
        var second = await Run(directory, feed, new());

        await Verify(
                new
                {
                    first,
                    accepted,
                    second
                })
            .AppendContentAsFile(await File.ReadAllTextAsync(Path.Combine(directory.Path, "Beta", SnapshotStore.DefaultFileName)), "md", "Beta");
    }

    // The case the snapshot exists for: a version bump that leaves the measure alone passes without
    // anyone touching the snapshot, and one that changes the measure does not
    [Test]
    public async Task OnlyAChangedMeasureFailsTheRun()
    {
        using var directory = new TempDirectory();
        AddRepository(
            directory,
            "Alpha",
            """
            <PackageVersion Include="Acme.Widget" Version="1.0.0" />
            <PackageVersion Include="Acme.Gadget" Version="3.0.0" />
            """);
        var feed = Feed();
        await Run(directory, feed, new() { Accept = true });

        AddRepository(
            directory,
            "Alpha",
            """
            <PackageVersion Include="Acme.Widget" Version="1.1.0" />
            <PackageVersion Include="Acme.Gadget" Version="3.0.0" />
            """);
        var harmlessBump = await Run(directory, feed, new());

        AddRepository(
            directory,
            "Alpha",
            """
            <PackageVersion Include="Acme.Widget" Version="1.1.0" />
            <PackageVersion Include="Acme.Gadget" Version="3.0.1" />
            """);
        var changedMeasure = await Run(directory, feed, new());

        await Verify(
            new
            {
                harmlessBump,
                changedMeasure
            });
    }

    // The other half of a held release: the release after it, which changes nothing. That is said, and
    // does not fail the run, since there is nothing in it for anyone to look at.
    [Test]
    public async Task AFindingThatHasGoneAwayDoesNotFailTheRun()
    {
        using var directory = new TempDirectory();
        var feed = Feed().Add("Acme.Gadget", "3.0.2", now.AddDays(-1), Package("Acme.Gadget", "3.0.2", networkSource));
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Gadget" Version="3.0.1" />""");
        await Run(directory, feed, new() { Accept = true });

        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Gadget" Version="3.0.2" />""");
        var gone = await Run(directory, feed, new());
        var strict = await Run(directory, feed, new() { Strict = true });

        // What that costs: the snapshot was not touched and still has the finding, so its return is
        // nothing new either
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Gadget" Version="3.0.1" />""");
        var backAgain = await Run(directory, feed, new());

        // Accepting drops the finding from the snapshot, and its return is then a difference again
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Gadget" Version="3.0.2" />""");
        var accepted = await Run(directory, feed, new() { Accept = true });
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Gadget" Version="3.0.1" />""");
        var backAfterAccepting = await Run(directory, feed, new());

        await Verify(
            new
            {
                gone,
                strict,
                backAgain,
                accepted,
                backAfterAccepting
            });
    }

    [Test]
    public async Task OneSnapshotForEveryRepository()
    {
        using var directory = new TempDirectory();
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Widget" Version="1.1.0" />""");
        AddRepository(
            directory,
            "Beta",
            """
            <PackageVersion Include="Acme.Widget" Version="1.1.0" />
            <PackageVersion Include="Acme.Gadget" Version="3.0.0" />
            """);
        var snapshot = Path.Combine(directory.Path, "all.verified.md");

        var result = await Run(directory, Feed(), new() { Snapshot = snapshot, Accept = true });

        await Assert.That(File.Exists(Path.Combine(directory.Path, "Alpha", SnapshotStore.DefaultFileName))).IsFalse();
        await Verify(result)
            .AppendContentAsFile(await File.ReadAllTextAsync(snapshot), "md", "all");
    }

    [Test]
    public async Task Cooldown()
    {
        using var directory = new TempDirectory();
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Gadget" Version="3.0.1" />""");
        var feed = Feed();
        await Run(directory, feed, new() { Accept = true });

        var inside = await Run(directory, feed, new() { Cooldown = 7 });
        var outside = await Run(directory, feed, new() { Cooldown = 1 });

        await Verify(
            new
            {
                inside,
                outside
            });
    }

    // Part of an answer is not written down: packages would seem to vanish that have not
    [Test]
    public async Task AFailureWritesNoSnapshot()
    {
        using var directory = new TempDirectory();
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Widget" Version="1.1.0" />""");
        var feed = new FakeFeed()
            .Add("Acme.Widget", "1.1.0", now, PackageFactory.Text("this is not a zip file"));

        var result = await Run(directory, feed, new() { Accept = true });

        await Assert.That(result.Exit).IsEqualTo(2);
        await Assert.That(File.Exists(Path.Combine(directory.Path, "Alpha", SnapshotStore.DefaultFileName))).IsFalse();
    }

    // A host that cannot be asked stops the run. Carrying on would write down answers as if it had agreed.
    [Test]
    public async Task ASourceHostThatCannotBeAskedWritesNoSnapshot()
    {
        using var directory = new TempDirectory();
        AddRepository(
            directory,
            "Alpha",
            """
            <PackageVersion Include="Acme.Widget" Version="1.1.0" />
            <PackageVersion Include="Acme.Gadget" Version="3.0.1" />
            """);

        var result = await Run(directory, Feed(), new() { Accept = true }, new FailingSourceHost("The request limit was reached."));

        await Assert.That(File.Exists(Path.Combine(directory.Path, "Alpha", SnapshotStore.DefaultFileName))).IsFalse();
        await Verify(result);
    }

    // Acme.Gadget 3.0.1 is on the malware list and still on the feed. Acme.Vanished is on the list and
    // gone from the feed, which is how most listed packages end up.
    [Test]
    public async Task MalwareList()
    {
        using var directory = new TempDirectory();
        AddRepository(
            directory,
            "Alpha",
            """
            <PackageVersion Include="Acme.Widget" Version="1.1.0" />
            <PackageVersion Include="Acme.Gadget" Version="3.0.1" />
            <PackageVersion Include="Acme.Vanished" Version="1.0.0" />
            """);
        var feed = Feed();
        var malware = new FakeMalwareList()
            .Add("MAL-2026-10", "Acme.Gadget", "3.0.1")
            .Add("MAL-2026-11", "Acme.Vanished", "1.0.0")
            .Add("MAL-2026-12", "Acme.Unused", "1.0.0");

        // Accepting writes the snapshot down and still fails
        var accepted = await Run(directory, feed, new() { Accept = true }, malware: malware);
        // The snapshot matches, and the run fails all the same
        var afterAccepting = await Run(directory, feed, new(), malware: malware);
        // Neither listed package is among them
        var packagesOpened = feed.Opened.Order().ToList();
        var snapshot = await File.ReadAllTextAsync(Path.Combine(directory.Path, "Alpha", SnapshotStore.DefaultFileName));
        var nothingListed = await Run(directory, feed, new(), malware: new FakeMalwareList().Add("MAL-2026-12", "Acme.Unused", "1.0.0"));

        await Verify(
                new
                {
                    accepted,
                    afterAccepting,
                    packagesOpened,
                    nothingListed
                })
            .AppendContentAsFile(snapshot, "md", "Alpha");
    }

    // Acme.Widget is on no list. One of its owners also owns Acme.Trap, which is.
    [Test]
    public async Task ASharedOwnerIsHeldUntilAccepted()
    {
        using var directory = new TempDirectory();
        using var kept = new TempDirectory();
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Widget" Version="1.1.0" />""");
        var feed = Feed().Own("Acme.Trap", "Mallory");
        // nuget.org writes the owners into a package as it is published. The packages made here are not
        // signed, so the owners are added to what was read from them.
        var cache = new FactsCache(kept.Path);
        foreach (var version in new[] { "1.0.0", "1.1.0" })
        {
            var facts = await PackageFactory.Inspect(Package("Acme.Widget", version, quietSource));
            await cache.Write(facts with { Owners = ["acme", "mallory"] });
        }

        var malware = new FakeMalwareList()
            .Add("MAL-2026-20", "Acme.Trap", "1.0.0")
            .Add("MAL-2026-21", "Acme.Vanished", "1.0.0");

        var before = await Run(directory, feed, new(), malware: malware, cache: cache);
        var accepted = await Run(directory, feed, new() { Accept = true }, malware: malware, cache: cache);
        var afterAccepting = await Run(directory, feed, new(), malware: malware, cache: cache);
        var snapshot = await File.ReadAllTextAsync(Path.Combine(directory.Path, "Alpha", SnapshotStore.DefaultFileName));
        var ownersNotAsked = await Run(directory, feed, new() { NoMalwareOwners = true }, malware: malware, cache: cache);

        await Verify(
                new
                {
                    before,
                    accepted,
                    afterAccepting,
                    ownersNotAsked
                })
            .AppendContentAsFile(snapshot, "md", "Alpha");
    }

    [Test]
    public async Task AnIdThatStartsWithSomeoneElsesPackageIsHeld()
    {
        using var directory = new TempDirectory();
        using var kept = new TempDirectory();
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Widget" Version="1.1.0" />""");
        // nuget.org writes the owners into a package as it is published. The packages made here are not
        // signed, so the owners are added to what was read from them.
        var cache = new FactsCache(kept.Path);
        foreach (var version in new[] { "1.0.0", "1.1.0" })
        {
            var facts = await PackageFactory.Inspect(Package("Acme.Widget", version, quietSource));
            await cache.Write(facts with { Owners = ["newcomer"] });
        }

        var search = new FakeOwnerSearch()
            .Reserve("Acme", "acme")
            .List("Acme.Widget", "newcomer");

        var asked = await Run(directory, Feed(), new(), cache: cache, ownerSearch: search);
        var notAsked = await Run(directory, Feed(), new() { NoOwnerSearch = true }, cache: cache, ownerSearch: search);

        await Verify(
            new
            {
                asked,
                notAsked
            });
    }

    // A report against another version of a package in use is something to look at once. It is the
    // version in use being listed that no snapshot makes acceptable.
    [Test]
    public async Task AnotherVersionListedCanBeAccepted()
    {
        using var directory = new TempDirectory();
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Gadget" Version="3.0.0" />""");
        var feed = Feed();
        var malware = new FakeMalwareList().Add("MAL-2026-10", "Acme.Gadget", "3.0.1");

        var before = await Run(directory, feed, new(), malware: malware);
        var accepted = await Run(directory, feed, new() { Accept = true }, malware: malware);
        var afterAccepting = await Run(directory, feed, new(), malware: malware);

        await Verify(
            new
            {
                before,
                accepted,
                afterAccepting
            });
    }

    // The way past a report that is wrong: that one report is set aside, the package is measured like
    // any other, and the snapshot says what was done
    [Test]
    public async Task AReportSetAsideNoLongerFailsTheRun()
    {
        using var directory = new TempDirectory();
        AddRepository(
            directory,
            "Alpha",
            """
            <PackageVersion Include="Acme.Widget" Version="1.1.0" />
            <PackageVersion Include="Acme.Gadget" Version="3.0.1" />
            """);
        var feed = Feed();
        var malware = new FakeMalwareList().Add("MAL-2026-10", "Acme.Gadget", "3.0.1");
        var setAside = new Options
        {
            // The second names nothing in use
            IgnoreMalwareReports = ["MAL-2026-10", "MAL-2026-99"]
        };

        var listed = await Run(directory, feed, new() { Accept = true }, malware: malware);
        var setAsideAndAccepted = await Run(directory, feed, setAside with { Accept = true }, malware: malware);
        var afterAccepting = await Run(directory, feed, setAside, malware: malware);
        var snapshot = await File.ReadAllTextAsync(Path.Combine(directory.Path, "Alpha", SnapshotStore.DefaultFileName));

        await Verify(
                new
                {
                    listed,
                    setAsideAndAccepted,
                    afterAccepting
                })
            .AppendContentAsFile(snapshot, "md", "Alpha");
    }

    // A dependency of which no unlisted version is left comes along with the package that asks for it
    [Test]
    public async Task AListedDependencyFailsTheRun()
    {
        using var directory = new TempDirectory();
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.App" Version="1.0.0" />""");
        const string dependencies =
            """
            <dependencies>
              <group targetFramework="net8.0">
                <dependency id="Acme.Vanished" version="1.0.0" />
                <dependency id="Acme.Gadget" version="3.0.0" />
              </group>
            </dependencies>
            """;
        var feed = Feed()
            .Add(
                "Acme.App",
                "1.0.0",
                now.AddDays(-30),
                PackageFactory.Create(
                    "Acme.App",
                    "1.0.0",
                    PackageFactory.SourceMetadata + dependencies,
                    ("lib/net8.0/Acme.App.dll", Compiler.Compile(quietSource, "Acme.App"))));
        var malware = new FakeMalwareList()
            .Add("MAL-2026-10", "Acme.Gadget", "3.0.1")
            .Add("MAL-2026-11", "Acme.Vanished", "1.0.0");

        var accepted = await Run(directory, feed, new() { Accept = true }, malware: malware);
        var afterAccepting = await Run(directory, feed, new(), malware: malware);

        await Verify(
            new
            {
                accepted,
                afterAccepting
            });
    }

    // A list that cannot be fetched stops the run. Carrying on would write every package down as clean.
    [Test]
    public async Task AMalwareListThatCannotBeFetchedWritesNoSnapshot()
    {
        using var directory = new TempDirectory();
        AddRepository(
            directory,
            "Alpha",
            """
            <PackageVersion Include="Acme.Widget" Version="1.1.0" />
            <PackageVersion Include="Acme.Gadget" Version="3.0.1" />
            """);

        var result = await Run(directory, Feed(), new() { Accept = true }, malware: new FailingMalwareList("The malware list could not be fetched."));

        await Assert.That(File.Exists(Path.Combine(directory.Path, "Alpha", SnapshotStore.DefaultFileName))).IsFalse();
        await Verify(result);
    }

    // HttpClient reports a request that took too long as one that was cancelled. Nobody stopped the run,
    // so it has to say which package it could not measure.
    [Test]
    public async Task ARequestThatTimesOutStopsNoRun()
    {
        using var directory = new TempDirectory();
        AddRepository(
            directory,
            "Alpha",
            """
            <PackageVersion Include="Acme.Widget" Version="1.1.0" />
            <PackageVersion Include="Acme.Gadget" Version="3.0.1" />
            """);
        using var client = new HttpClient(new StalledHandler())
        {
            Timeout = TimeSpan.FromMilliseconds(50)
        };
        var feed = Feed();
        feed.Answering = (id, cancel) => id == "Acme.Gadget" ? client.GetAsync("https://example.com", cancel) : Task.CompletedTask;

        var measured = await Run(directory, feed, new());
        var history = await Run(directory, feed, new() { History = 5 });

        await Assert.That(measured.Exit).IsEqualTo(2);
        await Assert.That(measured.Output).Contains("Could not measure:");
        await Assert.That(measured.Output).Contains("Acme.Gadget 3.0.1: ");
        await Assert.That(measured.Output).DoesNotContain("Acme.Widget 1.1.0: ");
        await Assert.That(history.Exit).IsEqualTo(0);
        await Assert.That(history.Output).Contains("Could not be read:");
        await Assert.That(history.Output).Contains("Acme.Gadget: ");
    }

    [Test]
    public async Task ARunThatIsStoppedStops()
    {
        using var directory = new TempDirectory();
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Widget" Version="1.1.0" />""");
        using var source = new CancelSource();
        var feed = Feed();
        feed.Answering = async (_, cancel) =>
        {
            await source.CancelAsync();
            await Task.Delay(Timeout.Infinite, cancel);
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => Run(directory, feed, new(), cancel: source.Token));
    }

    class StalledHandler :
        HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
        {
            await Task.Delay(Timeout.Infinite, cancel);
            return new();
        }
    }

    // The back-test: every release the feed has, judged against the one before it
    [Test]
    public async Task History()
    {
        using var directory = new TempDirectory();
        AddRepository(
            directory,
            "Alpha",
            """
            <PackageVersion Include="Acme.Widget" Version="1.1.0" />
            <PackageVersion Include="Acme.Gadget" Version="3.0.1" />
            """);

        var result = await Run(directory, Feed(), new() { History = 5 });

        await Assert.That(File.Exists(Path.Combine(directory.Path, "Alpha", SnapshotStore.DefaultFileName))).IsFalse();
        await Verify(result);
    }

    [Test]
    public async Task ParseOptions()
    {
        var options = Options.Parse(
        [
            "one",
            "--accept",
            "--strict",
            "--snapshot",
            "all.verified.md",
            "two",
            "--cooldown",
            "7",
            "--history",
            "6",
            "--transitive",
            "--verbose",
            "--no-cache",
            "--no-github",
            "--no-malware-list",
            "--no-malware-owners",
            "--no-owner-search",
            "--ignore-malware-report",
            "MAL-2024-11505",
            "--ignore-malware-report",
            "mal-2026-7"
        ]);

        await Verify(options);
    }

    [Test]
    [Arguments("--snapshot")]
    [Arguments("--snapshot", "all.md")]
    [Arguments("--cooldown", "soon")]
    [Arguments("--cooldown", "0")]
    [Arguments("--history", "0")]
    [Arguments("--ignore-malware-report")]
    [Arguments("--ignore-malware-report", "Acme.Gadget")]
    [Arguments("--ignore-malware-report", "MAL-2024")]
    [Arguments("--unknown")]
    public async Task RejectedOptions(params string[] arguments)
    {
        var exception = Assert.Throws<ArgumentException>(() => Options.Parse(arguments));
        await Verify(exception.Message)
            .UseParameters(string.Join(" ", arguments));
    }

    static FakeNpm Npm() =>
        new FakeNpm()
            .Add(
                "widget",
                new NpmRelease("1.0.0", now.AddDays(-90))
                {
                    TrustedPublisher = "github",
                    Provenance = "https://github.com/acme/widget"
                },
                new NpmRelease("1.0.1", now.AddDays(-2))
                {
                    Files = [("index.js", "fetch('https://example.com');")]
                })
            .Add("gadget", new NpmRelease("2.0.0", now.AddDays(-90))
            {
                Owners = ["mallory"]
            })
            .Search("acme", ("widget", ["acme"]))
            .Search("mallory", ("gadget", ["mallory"]), ("evil", ["mallory"]));

    static void AddNpm(TempDirectory directory, string name, string widget)
    {
        directory.AddRepository(name);
        directory.Write($"{name}/web/package.json", """{ "dependencies": { "widget": "^1.0.0", "gadget": "^2.0.0" } }""");
        directory.Write(
            $"{name}/web/package-lock.json",
            $$"""
              {
                "lockfileVersion": 3,
                "packages": {
                  "": {},
                  "node_modules/widget": { "version": "{{widget}}" },
                  "node_modules/gadget": { "version": "2.0.0" }
                }
              }
              """);
        directory.Write($"{name}/example/package.json", """{ "dependencies": { "unlocked": "^1.0.0" } }""");
    }

    // What happens when an option is left out is as much a part of it as what it does
    [Test]
    public async Task EveryOptionStatesItsDefault()
    {
        var options = Options
            .Usage
            .Split("\n\n")
            .Single(_ => _.StartsWith("--accept"))
            .Split("\n--")
            .Where(_ => !_.StartsWith("help "));
        foreach (var option in options)
        {
            await Assert.That(option).Contains("Default: ");
        }
    }

    // A repository with both kinds has both in one snapshot
    [Test]
    public async Task BothKindsOfPackage()
    {
        using var directory = new TempDirectory();
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Widget" Version="1.1.0" />""");
        AddNpm(directory, "Alpha", "1.0.0");
        using var npm = Npm().Feed();
        var npmMalware = new FakeMalwareList().Add("MAL-2025-1", "evil").Add("MAL-2025-2", "elsewhere");
        PackageSource[] more = [new(npm, npmMalware, _ => new NpmMalwareOwners(_, npm), npm)];
        var malware = new FakeMalwareList().Add("MAL-2024-1", "Acme.Listed");

        var accepted = await Run(directory, Feed(), new()
        {
            Accept = true
        }, malware: malware, more: more);
        AddNpm(directory, "Alpha", "1.0.1");
        var changed = await Run(directory, Feed(), new()
        {
            Cooldown = 7
        }, malware: malware, more: more);
        // One report is in one list or the other, and is met in only one
        var setAside = await Run(directory, Feed(), new()
        {
            IgnoreMalwareReports = ["MAL-2025-1", "MAL-2030-1"]
        }, malware: malware, more: more);
        var spanning = await Run(directory, Feed(), new()
        {
            Snapshot = Path.Combine(directory.Path, "all.verified.md"),
            Accept = true
        }, more: more);

        await Verify(
                new
                {
                    accepted,
                    changed,
                    setAside,
                    spanning
                })
            .AppendContentAsFile(await File.ReadAllTextAsync(Path.Combine(directory.Path, "Alpha", SnapshotStore.DefaultFileName)), "md", "Alpha");
    }

    // Two hundred megabytes of malware reports are not fetched for a repository that has no use for them
    [Test]
    public async Task NothingIsAskedOfNpmWithoutNpmPackages()
    {
        using var directory = new TempDirectory();
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Widget" Version="1.1.0" />""");
        var fake = Npm();
        using var npm = fake.Feed();
        PackageSource[] more = [new(npm, new FailingMalwareList("asked for"), _ => new NpmMalwareOwners(_, npm), npm)];

        var result = await Run(directory, Feed(), new()
        {
            Accept = true
        }, more: more);

        await Assert.That(result.Exit).IsEqualTo(0);
        await Assert.That(result.Output).DoesNotContain("npm");
        await Assert.That(fake.Http.Requests.Count).IsEqualTo(0);
    }

    [Test]
    public async Task HistoryOfBothKinds()
    {
        using var directory = new TempDirectory();
        AddRepository(directory, "Alpha", """<PackageVersion Include="Acme.Gadget" Version="3.0.1" />""");
        AddNpm(directory, "Alpha", "1.0.1");
        using var npm = Npm().Feed();

        await Verify(await Run(directory, Feed(), new()
        {
            History = 5
        }, more: [new(npm)]));
    }
}
