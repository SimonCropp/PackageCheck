public class NpmFeedTests
{
    static readonly DateTimeOffset day = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    static FakeNpm Npm() =>
        new FakeNpm()
            .Add(
                "@acme/widget",
                new NpmRelease("1.0.0", day.AddDays(-400))
                {
                    Deprecated = "Use 2.\nReally."
                },
                new NpmRelease("1.0.1", day.AddDays(-300))
                {
                    Unpublished = true
                },
                new NpmRelease("2.0.0", day.AddDays(-90))
                {
                    Owners = ["acme", "bob"]
                },
                new NpmRelease("3.0.0-beta.1", day.AddDays(-30)),
                new NpmRelease("2.1.0", day.AddDays(-10))
                {
                    Owners = ["acme", "bob", "carol"],
                    TrustedPublisher = "github",
                    Provenance = "https://github.com/acme/widget"
                })
            .Advise("@acme/widget", "high", "<2.0.0", "https://github.com/advisories/GHSA-aaaa-bbbb-cccc");

    [Test]
    public async Task Versions()
    {
        var npm = Npm();
        using var feed = npm.Feed();
        await Verify(
            new
            {
                versions = await feed.GetVersions("@acme/widget"),
                owners = await feed.GetOwners("@acme/widget"),
                repository = await feed.GetRepository("@acme/widget", "2.0.0"),
                // Names are not matched by case, and one that is no name is not asked for
                otherCase = await feed.GetVersions("@Acme/Widget"),
                noName = await feed.GetVersions("../-/whoami"),
                npm.Http.Requests
            });
    }

    [Test]
    public async Task Facts()
    {
        var npm = Npm();
        using var feed = npm.Feed();
        await Verify(
            new
            {
                before = await feed.ReadFacts("@acme/widget", "2.0.0"),
                latest = await feed.ReadFacts("@acme/widget", "2.1.0"),
                gone = await feed.ReadFacts("@acme/widget", "1.0.1"),
                npm.Http.Requests
            });
    }

    // What npm leaves behind when it takes a package down is not a version of the package
    [Test]
    public async Task SecurityHoldingPackage()
    {
        var npm = new FakeNpm().Add(
            "acme-evil",
            new NpmRelease("0.0.1-security", day)
            {
                Owners = ["npm"],
                PackageJson = """{ "repository": "github:npm/security-holder" }"""
            });
        using var feed = npm.Feed();

        await Assert.That((await feed.GetVersions("acme-evil")).Count).IsEqualTo(0);
        await Assert.That(await feed.GetOwners("acme-evil")).IsNull();
        await Assert.That(await feed.ReadFacts("acme-evil", "0.0.1-security")).IsNull();
    }

    // Nothing is read out of a file that is not the one npm says it is
    [Test]
    public async Task AFileThatWasSwapped()
    {
        var npm = Npm();
        npm.Http.AddFile("https://registry.npmjs.org/@acme/widget/-/widget-2.0.0.tgz", NpmFactory.Create("{}"), null);
        using var feed = npm.Feed();

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => feed.ReadFacts("@acme/widget", "2.0.0"));

        await Assert.That(exception!.Message).IsEqualTo("The file npm gave for @acme/widget 2.0.0 is not the one it says it has.");
    }

    // npm is slow to say, or unwell. Neither is the same as saying there is no such package.
    [Test]
    public async Task AFailureIsNotAnAnswer()
    {
        var npm = Npm();
        npm.Http.Add("https://registry.npmjs.org/@acme%2fwidget", System.Net.HttpStatusCode.ServiceUnavailable);
        using var feed = npm.Feed();

        await Assert.ThrowsAsync<HttpRequestException>(() => feed.GetVersions("@acme/widget"));
    }

    [Test]
    public async Task Provenance()
    {
        static async Task<string> Read(Action<FakeNpm> change)
        {
            var npm = Npm();
            change(npm);
            using var feed = npm.Feed();
            var facts = (await feed.ReadFacts("@acme/widget", "2.1.0"))!;
            var found = facts.Npm!.Provenance;
            var integrity = IntegrityRules.Evaluate(facts);
            var findings = string.Join(", ", integrity.Findings.Select(_ => $"{_.Rule}: {_.Message}"));
            return $"{found?.Repository} {found?.Commit?[..7]} {found?.NamesPackage} -> {integrity.Level} {findings}";
        }

        const string older =
            """
            {
              "subject": [{ "digest": { "sha512": "00" } }],
              "predicate": {
                "invocation": {
                  "configSource": { "uri": "git+https://github.com/acme/widget@refs/heads/main", "digest": { "sha1": "0123456789abcdef0123456789abcdef01234567" } }
                }
              }
            }
            """;

        await Verify(
            new
            {
                intact = await Read(_ =>
                {
                }),
                aboutAnotherFile = await Read(_ => _.Attest("@acme/widget", "2.1.0", older, "https://slsa.dev/provenance/v0.2")),
                saysNothing = await Read(_ => _.Attest("@acme/widget", "2.1.0", "{}")),
                cannotBeRead = await Read(_ => _.Attest("@acme/widget", "2.1.0", "not json")),
                lost = await Read(_ => _.LoseAttestation("@acme/widget", "2.1.0"))
            });
    }

    [Test]
    public async Task WhoOwnsWhat()
    {
        var npm = Npm()
            .Search("bob", ("@acme/widget", ["acme", "bob"]), ("bobs-own", ["bob"]), ("not-bobs", ["bobby"]))
            .Search("carol", ("@acme/widget", ["acme", "carol"]), ("@acme/gadget", ["carol", "acme"]));
        using var feed = npm.Feed();

        await Assert.That(await feed.OwnsWith("bob", ["acme"], "@acme/widget")).IsFalse();
        await Assert.That(await feed.OwnsWith("carol", ["acme"], "@acme/widget")).IsTrue();
        await Assert.That(string.Join(", ", await feed.GetOwned("bob", 1000, default))).IsEqualTo("@acme/widget, bobs-own");
        await Assert.ThrowsAsync<HttpRequestException>(() => feed.OwnsWith("dave", ["acme"], "@acme/widget"));
    }
}
