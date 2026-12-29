public class NpmCheckerTests
{
    static readonly DateTimeOffset now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    static string DependsOn(string id, string range) =>
        $$"""{ "license": "MIT", "repository": "github:acme/widget", "dependencies": { "{{id}}": "{{range}}" } }""";

    static async Task<PackageMeasure> Check(FakeNpm npm, IMalwareList? malware, UsedPackage package)
    {
        using var feed = npm.Feed();
        return await new PackageChecker(feed, null, new FixedTime(now), null, malware).Check(package);
    }

    static string Describe(PackageMeasure measure) =>
        $"{measure.Release.Verdict}, {measure.Integrity.Level}, {measure.Stewardship.State}, {measure.Exposure.Level}: {string.Join("; ", measure.Release.Findings.Where(_ => !_.IsNote).Select(_ => $"{_.Rule} {_.Message}"))}";

    // The versions made while a package was taken over are gone from npm, and the package is not. What matters
    // of a dependency is what installing it could still give.
    [Test]
    public async Task ADependencyThatWasTakenOver()
    {
        static async Task<string> Release(string range, NpmRelease[] releases, params string[] reported)
        {
            var npm = new FakeNpm()
                .Add("widget", new NpmRelease("1.0.0", now.AddDays(-90))
                {
                    PackageJson = DependsOn("gadget", range)
                });
            if (releases.Length > 0)
            {
                npm.Add("gadget", releases);
            }

            var malware = new FakeMalwareList().Add("MAL-2025-1", "gadget", reported);
            return Describe(await Check(npm, malware, new("widget", "1.0.0")));
        }

        var one = new NpmRelease("1.2.0", now.AddDays(-900));
        var bad = new NpmRelease("5.6.1", now.AddDays(-400));
        var good = new NpmRelease("5.6.2", now.AddDays(-390));
        await Verify(
            new
            {
                takenDown = await Release("^5.0.0", [
                    bad with
                    {
                        Unpublished = true
                    },
                    good
                ], "5.6.1"),
                stillThere = await Release("^5.0.0", [bad, good], "5.6.1"),
                stillThereAndNotAccepted = await Release("^1.0.0", [one, bad, good], "5.6.1"),
                onlyThatOneAccepted = await Release("5.6.1", [bad, good], "5.6.1"),
                onlyThatOneAcceptedAndGone = await Release("5.6.1", [
                    bad with
                    {
                        Unpublished = true
                    },
                    good
                ], "5.6.1"),
                wholePackageGone = await Release("^1.0.0", [])
            });
    }

    // An owner is added in the release that takes on a package made days before. Who published that package is
    // what tells a part split off from something the new owner brought along.
    [Test]
    public async Task AnOwnerAndAYoungDependency()
    {
        static async Task<string> Release(params NpmRelease[] releases)
        {
            var npm = new FakeNpm()
                .Add(
                    "widget",
                    new NpmRelease("1.0.0", now.AddDays(-90)),
                    new NpmRelease("1.0.1", now.AddDays(-30))
                    {
                        Owners = ["acme", "newcomer"],
                        PackageJson = DependsOn("widget-win32", "1.0.1")
                    })
                .Add("widget-win32", releases);
            return Describe(await Check(npm, null, new("widget", "1.0.1")));
        }

        // The first owner of each is the account that published it
        var split = new NpmRelease("1.0.1", now.AddDays(-32));
        await Verify(
            new
            {
                byAnOwner = await Release(split with
                {
                    Owners = ["acme", "newcomer"]
                }),
                byTheNewOwner = await Release(split with
                {
                    Owners = ["newcomer"]
                }),
                byAnotherThatListsAnOwner = await Release(split with
                {
                    Owners = ["mallory", "acme"]
                }),
                byAnotherSinceTheFirstVersion = await Release(
                    split with
                    {
                        Version = "1.0.0"
                    },
                    split with
                    {
                        Owners = ["mallory"]
                    }),
                byABuildService = await Release(split with
                {
                    TrustedPublisher = "github"
                })
            });
    }

    // One that comes from somewhere else has the same name and version as something on npm and may be nothing
    // like it, unless the file is the same file
    [Test]
    public async Task APackageFromElsewhere()
    {
        var npm = new FakeNpm().Add("widget", new NpmRelease("1.0.0", now.AddDays(-90)));
        using var feed = npm.Feed();
        await using var file = await feed.OpenPackage("widget", "1.0.0");
        var hash = $"sha512-{Convert.ToBase64String(await System.Security.Cryptography.SHA512.HashDataAsync(file!))}";
        var used = new UsedPackage("widget", "1.0.0")
        {
            Ecosystem = Ecosystem.Npm,
            Source = "https://npm.example.com"
        };

        await Verify(
            new
            {
                sameFile = Describe(await Check(npm, null, used with
                {
                    Hash = hash
                })),
                anotherFile = Describe(await Check(npm, null, used with
                {
                    Hash = "sha512-AAAA"
                })),
                noTelling = await Check(npm, null, used),
                notOnNpm = Describe(await Check(npm, null, new("@corp/secret", "1.0.0")))
            });
    }

    // A version npm has taken down is told from a package it never had
    [Test]
    public async Task AVersionThatIsGone()
    {
        var npm = new FakeNpm().Add(
            "widget",
            new NpmRelease("1.0.0", now.AddDays(-90)),
            new NpmRelease("1.0.1", now.AddDays(-80))
            {
                Unpublished = true
            },
            new NpmRelease("1.0.2", now.AddDays(-70)));

        await Assert
            .That(Describe(await Check(npm, null, new("widget", "1.0.1"))))
            .IsEqualTo("Block, Unknown, Active, Unknown: PC152 this version is not on npm, though the package is; PC003 the package could not be read, so nothing in it was compared");
    }

    // What npm could not find may only have been slow to get there, so it is asked for again
    [Test]
    public async Task WhatIsKept()
    {
        using var directory = new TempDirectory();
        var cache = new FactsCache(directory.Path);
        var npm = new FakeNpm()
            .Add("@acme/Widget", new NpmRelease("1.0.0", now.AddDays(-90))
            {
                Provenance = "https://github.com/acme/widget"
            })
            .Add("lost", new NpmRelease("1.0.0", now.AddDays(-90))
            {
                Provenance = "https://github.com/acme/widget"
            })
            .LoseAttestation("lost", "1.0.0");

        async Task<string> Run()
        {
            using var feed = npm.Feed();
            var checker = new PackageChecker(feed, cache, new FixedTime(now));
            npm.Http.Requests.Clear();
            await checker.Check("@acme/Widget", "1.0.0");
            await checker.Check("lost", "1.0.0");
            return string.Join("\n", npm.Http.Requests.Where(_ => _.Contains(".tgz")).Select(_ => _.Split(' ')[1]));
        }

        await Verify(
            new
            {
                first = await Run(),
                second = await Run(),
                files = Directory
                    .EnumerateFiles(directory.Path, "*", SearchOption.AllDirectories)
                    .Select(_ => Path.GetRelativePath(directory.Path, _).Replace('\\', '/'))
            });
    }
}
