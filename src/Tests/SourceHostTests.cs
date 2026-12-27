public class SourceHostTests
{
    const string repository = "https://github.com/acme/widget";
    const string api = "https://api.github.com/repos/acme/widget";

    static readonly DateTimeOffset now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    static PackageFacts Facts(SourceEvidence? source = null) =>
        new()
        {
            Id = "Acme.Widget",
            Version = "1.0.0",
            Repository = repository,
            Commit = PackageFactory.Commit,
            Source = source ?? new()
        };

    static readonly SourceEvidence traced = new()
    {
        Assemblies = 1,
        WithSymbols = 1,
        SourceLinked = 1,
        Deterministic = 1,
        MatchingCommit = 1
    };

    static readonly RepositoryState live = new(true, false);
    static readonly RepositoryState archived = new(true, true);
    static readonly RepositoryState gone = new(false, false);

    [Test]
    [Arguments("https://github.com/acme/widget", "https://github.com/acme/widget")]
    [Arguments("https://github.com/acme/widget.git", "https://github.com/acme/widget")]
    [Arguments("https://github.com/acme/widget/", "https://github.com/acme/widget")]
    [Arguments("http://github.com/acme/widget", "https://github.com/acme/widget")]
    [Arguments("git://github.com/acme/widget", "https://github.com/acme/widget")]
    [Arguments("git@github.com:acme/widget.git", "https://github.com/acme/widget")]
    [Arguments("ssh://git@github.com/acme/widget.git", "https://github.com/acme/widget")]
    [Arguments("git+https://github.com/acme/widget.git", "https://github.com/acme/widget")]
    [Arguments("https://www.GitHub.com/acme/widget/tree/main/src", "https://github.com/acme/widget")]
    [Arguments("https://gitlab.com/acme/group/widget.git", "https://gitlab.com/acme/group/widget")]
    [Arguments("https://dev.azure.com/acme/_git/widget", "https://dev.azure.com/acme/_git/widget")]
    [Arguments("https://go.microsoft.com/fwlink/?linkid=868515", "https://go.microsoft.com/fwlink?linkid=868515")]
    [Arguments("https://git.acme.example:8443/widget.git", "https://git.acme.example:8443/widget")]
    [Arguments("  ", null)]
    public async Task RepositorySpelledOneWay(string declared, string? expected) =>
        await Assert.That(RepositoryUrl.Normalize(declared)).IsEqualTo(expected);

    [Test]
    public async Task CommitFound()
    {
        var integrity = IntegrityRules.Evaluate(Facts(traced), new(live, true));
        await Assert.That(integrity.Level).IsEqualTo(IntegrityLevel.SourceLinked);
        await Assert.That(integrity.Findings.Count).IsEqualTo(0);
    }

    // The package says where it was built from, and that turns out not to be so
    [Test]
    public Task CommitNotInTheRepository() =>
        Verify(IntegrityRules.Evaluate(Facts(traced), new(live, false)));

    [Test]
    public Task RepositoryNotPublic() =>
        Verify(
            new
            {
                sourceLinked = IntegrityRules.Evaluate(Facts(traced), new(gone, false)),
                declared = IntegrityRules.Evaluate(Facts(), new(gone, false))
            });

    // With no claim there is nothing for the host to contradict
    [Test]
    public async Task NothingNamedNothingChecked()
    {
        var facts = Facts() with
        {
            Commit = null
        };
        var integrity = IntegrityRules.Evaluate(facts, new(live, false));
        await Assert.That(integrity.Level).IsEqualTo(IntegrityLevel.None);
        await Assert.That(integrity.Findings.Single().Rule).IsEqualTo("PC201");
    }

    static VersionInfo Version(string version, int daysAgo) =>
        new(version, now.AddDays(-daysAgo), true);

    [Test]
    public Task RepositoryArchived() =>
        Verify(StewardshipRules.Evaluate([Version("1.0.0", 900), Version("1.1.0", 30)], now, repository, archived));

    [Test]
    public Task RepositoryGone() =>
        Verify(StewardshipRules.Evaluate([Version("1.0.0", 900), Version("1.1.0", 30)], now, repository, gone));

    [Test]
    public async Task RepositoryLive()
    {
        var stewardship = StewardshipRules.Evaluate([Version("1.0.0", 900), Version("1.1.0", 30)], now, repository, live);
        await Assert.That(stewardship.State).IsEqualTo(StewardshipState.Active);
        await Assert.That(stewardship.Findings.Count).IsEqualTo(0);
    }

    static byte[] Package(string version, string repositoryUrl, string commit = PackageFactory.Commit) =>
        PackageFactory.Create(
            "Acme.Widget",
            version,
            $"""<repository type="git" url="{repositoryUrl}" commit="{commit}" />""",
            ("lib/net8.0/Acme.Widget.dll", Compiler.Compile("public class Widget;")));

    // An old version still in use names the repository the package has since left. What counts for
    // stewardship is where the package lives now.
    [Test]
    public async Task StewardshipAsksAboutTheLatestVersion()
    {
        var feed = new FakeFeed()
            .Add("Acme.Widget", "1.0.0", now.AddDays(-900), Package("1.0.0", "https://github.com/acme/old-widget"))
            .Add("Acme.Widget", "2.0.0", now.AddDays(-30), Package("2.0.0", repository));
        var host = new FakeSourceHost()
            .Add("https://github.com/acme/old-widget", archived, PackageFactory.Commit)
            .Add(repository, live, PackageFactory.Commit);
        var checker = new PackageChecker(feed, null, new FixedTime(now), host);

        var old = await checker.Check("Acme.Widget", "1.0.0");

        await Assert.That(old.Stewardship.State).IsEqualTo(StewardshipState.Active);
    }

    // A release whose commit is not where it says is less traceable than the release before it
    [Test]
    public async Task MissingCommitHoldsTheRelease()
    {
        const string other = "fedcba9876543210fedcba9876543210fedcba98";
        var feed = new FakeFeed()
            .Add("Acme.Widget", "1.0.0", now.AddDays(-90), Package("1.0.0", repository))
            .Add("Acme.Widget", "1.0.1", now.AddDays(-30), Package("1.0.1", repository, other));
        var host = new FakeSourceHost().Add(repository, live, PackageFactory.Commit);
        var checker = new PackageChecker(feed, null, new FixedTime(now), host);

        var measure = await checker.Check("Acme.Widget", "1.0.1");

        await Verify(
            new
            {
                measure.Release,
                measure.Integrity
            });
    }

    // A repository on a host that cannot be asked is taken at its word, as before
    [Test]
    public async Task OtherHostsAreNotAsked()
    {
        var feed = new FakeFeed()
            .Add("Acme.Widget", "1.0.0", now.AddDays(-30), Package("1.0.0", "https://gitlab.com/acme/widget"));
        var checker = new PackageChecker(feed, null, new FixedTime(now), new FakeSourceHost());

        var measure = await checker.Check("Acme.Widget", "1.0.0");

        await Assert.That(measure.Integrity.Level).IsEqualTo(IntegrityLevel.Declared);
        await Assert.That(measure.Stewardship.State).IsEqualTo(StewardshipState.Active);
    }

    static GitHubSourceHost Host(FakeHttp http, string? token = "a-token", string? cache = null) =>
        new(http, token, cache);

    [Test]
    public async Task GitHubRepository()
    {
        var http = new FakeHttp()
            .Add(api, System.Net.HttpStatusCode.OK, """{"full_name":"acme/widget","private":false,"archived":true}""")
            .Add("https://api.github.com/repos/acme/secret", System.Net.HttpStatusCode.OK, """{"private":true,"archived":false}""");
        using var host = Host(http);

        await Verify(
            new
            {
                archived = await host.GetRepository(repository),
                // Many packages come from one repository, and it is asked about once
                again = await host.GetRepository("https://github.com/Acme/Widget"),
                missing = await host.GetRepository("https://github.com/acme/nothing"),
                // A token can see what others cannot. The answer is the one everyone would get.
                privateToOthers = await host.GetRepository("https://github.com/acme/secret"),
                notAName = await host.GetRepository("https://github.com/acme/wid%20get"),
                elsewhere = await host.GetRepository("https://gitlab.com/acme/widget"),
                http.Requests
            });
    }

    // What GitHub said about a repository is kept, so a run soon after asks nothing
    [Test]
    public async Task GitHubRepositoryKeptBetweenRuns()
    {
        using var directory = new TempDirectory();
        var http = new FakeHttp()
            .Add(
                api,
                System.Net.HttpStatusCode.OK,
                """{"private":false,"archived":true}""",
                ("ETag", "\"first\""),
                ("Cache-Control", "private, max-age=60"),
                ("Vary", "Accept, Authorization"));
        RepositoryState? first;
        using (var host = Host(http, cache: directory.Path))
        {
            first = await host.GetRepository(repository);
        }

        RepositoryState? kept;
        using (var later = Host(http, cache: directory.Path))
        {
            kept = await later.GetRepository(repository);
        }

        // A token can see what others cannot, so what was kept for one token does not answer for another
        RepositoryState? withAnotherToken;
        using (var other = Host(http, "another-token", directory.Path))
        {
            withAnotherToken = await other.GetRepository(repository);
        }

        RepositoryState? withoutAToken;
        using (var anonymous = Host(http, null, directory.Path))
        {
            withoutAToken = await anonymous.GetRepository(repository);
        }

        // The tokens tell the kept answers apart, and are not themselves kept
        var written = string.Concat(
            Directory
                .GetFiles(directory.Path, "*", SearchOption.AllDirectories)
                .Select(_ => Path.GetFileName(_) + File.ReadAllText(_)));

        await Verify(
            new
            {
                first,
                kept,
                withAnotherToken,
                withoutAToken,
                tokenWritten = written.Contains("a-token") || written.Contains("another-token"),
                http.Requests
            });
    }

    // A repository that is missing, or that cannot be asked about, is asked about again next time
    [Test]
    public async Task GitHubFailuresAreNotKept()
    {
        using var directory = new TempDirectory();
        var http = new FakeHttp();
        RepositoryState? missing;
        using (var host = Host(http, cache: directory.Path))
        {
            missing = await host.GetRepository(repository);
        }

        http.Add(api, System.Net.HttpStatusCode.OK, """{"private":false,"archived":false}""");
        RepositoryState? created;
        using (var later = Host(http, cache: directory.Path))
        {
            created = await later.GetRepository(repository);
        }

        await Verify(
            new
            {
                missing,
                created,
                http.Requests
            });
    }

    // A renamed repository answers with where it went. The token has to go along, or the second
    // request counts against the far smaller limit for requests without one.
    [Test]
    public async Task GitHubRepositoryRenamed()
    {
        var http = new FakeHttp()
            .Add(
                "https://api.github.com/repos/acme/old-widget",
                System.Net.HttpStatusCode.MovedPermanently,
                "",
                ("Location", "https://api.github.com/repositories/42"))
            .Add("https://api.github.com/repositories/42", System.Net.HttpStatusCode.OK, """{"private":false,"archived":false}""");
        using var host = Host(http);

        await Verify(
            new
            {
                state = await host.GetRepository("https://github.com/acme/old-widget"),
                http.Requests
            });
    }

    // The token is GitHub's API's and nobody else's
    [Test]
    public async Task GitHubRedirectElsewhereIsNotFollowed()
    {
        var http = new FakeHttp()
            .Add(api, System.Net.HttpStatusCode.Found, "", ("Location", "https://example.com/repos/acme/widget"));
        using var host = Host(http);

        var exception = await Assert.ThrowsAsync<SourceHostException>(() => host.GetRepository(repository));

        await Verify(
            new
            {
                exception!.Message,
                http.Requests
            });
    }

    [Test]
    public async Task GitHubCommit()
    {
        using var directory = new TempDirectory();
        const string absent = "fedcba9876543210fedcba9876543210fedcba98";
        var http = new FakeHttp()
            .Add($"{api}/commits/{PackageFactory.Commit}", System.Net.HttpStatusCode.OK, PackageFactory.Commit)
            .Add($"{api}/commits/{absent}", System.Net.HttpStatusCode.UnprocessableEntity, """{"message":"No commit found for SHA"}""");
        bool? found;
        bool? missing;
        bool? notACommit;
        using (var host = Host(http, cache: directory.Path))
        {
            found = await host.HasCommit(repository, PackageFactory.Commit);
            missing = await host.HasCommit(repository, absent);
            notACommit = await host.HasCommit(repository, "main");
        }

        // A commit that was found is not asked about again, by this run or a later one
        bool? remembered;
        using (var later = Host(http, cache: directory.Path))
        {
            remembered = await later.HasCommit(repository, PackageFactory.Commit);
        }

        await Verify(
            new
            {
                found,
                missing,
                notACommit,
                remembered,
                http.Requests
            });
    }

    [Test]
    public async Task GitHubLimitReached()
    {
        var http = new FakeHttp()
            .Add(
                api,
                System.Net.HttpStatusCode.Forbidden,
                """{"message":"API rate limit exceeded"}""",
                ("x-ratelimit-remaining", "0"));
        using var withToken = Host(http);
        using var withoutToken = Host(http, null);

        var limited = await Assert.ThrowsAsync<SourceHostException>(() => withToken.GetRepository(repository));
        var anonymous = await Assert.ThrowsAsync<SourceHostException>(() => withoutToken.GetRepository(repository));

        await Verify(
            new
            {
                withToken = limited!.Message,
                withoutToken = anonymous!.Message
            });
    }
}
