using System.Text.Json;

public class OwnerSearchTests
{
    static readonly DateTimeOffset now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    const string quietSource = "public class Widget { public int Add(int left, int right) => left + right; }";

    // nuget.org writes the owners into a package as it is published. The packages made here are not
    // signed, so the owners are added to what was read from them.
    static async Task<ReleaseCheck> Release(IOwnerSearch? search, string id, string[] before, string[] after)
    {
        using var directory = new TempDirectory();
        var feed = new FakeFeed();
        var cache = new FactsCache(directory.Path);
        foreach (var (version, daysAgo, owners) in new[] { ("1.0.0", 400, before), ("1.0.1", 20, after) })
        {
            var package = PackageFactory.Create(
                id,
                version,
                PackageFactory.SourceMetadata,
                ($"lib/net8.0/{id}.dll", Compiler.Compile(quietSource, id)));
            feed.Add(id, version, now.AddDays(-daysAgo), package);
            var facts = await PackageFactory.Inspect(package);
            await cache.Write(facts with { Owners = owners });
        }

        var checker = new PackageChecker(feed, cache, new FixedTime(now), ownerSearch: search);
        var measure = await checker.Check(id, "1.0.1");
        return measure.Release;
    }

    static Task<ReleaseCheck> Release(IOwnerSearch? search, string id, params string[] owners) =>
        Release(search, id, owners, owners);

    static async Task IsNotHeld(ReleaseCheck release)
    {
        await Assert.That(release.Verdict).IsEqualTo(ReleaseVerdict.Pass);
        await Assert.That(release.Findings.Count).IsEqualTo(0);
    }

    // Acme.Widget is acme's, and nuget.org has reserved the name for them. Acme.Widget.Extras is
    // someone else's.
    static FakeOwnerSearch Search() =>
        new FakeOwnerSearch()
            .Reserve("Acme.Widget", "acme", "acme-build")
            .List("Acme.Widget.Extras", "newcomer");

    [Test]
    public async Task AnIdThatStartsWithSomeoneElsesPackage() =>
        await Verify(await Release(Search(), "Acme.Widget.Extras", "newcomer"));

    [Test]
    public async Task NotHeldWhenAnOwnerIsShared() =>
        await IsNotHeld(await Release(Search(), "Acme.Widget.Extras", "Acme-Build", "newcomer"));

    // The owners in the package are those of the day it was published
    [Test]
    public async Task NotHeldWhenAnOwnerOfTheOtherPackageWasAddedSince() =>
        await IsNotHeld(await Release(Search().List("Acme.Widget.Extras", "newcomer", "acme"), "Acme.Widget.Extras", "newcomer"));

    // Anyone may publish under a name that nuget.org has given to nobody
    [Test]
    public async Task NotHeldWhenTheNameIsReservedForNobody() =>
        await IsNotHeld(await Release(Search().List("Acme.Widget", "acme"), "Acme.Widget.Extras", "newcomer"));

    [Test]
    public async Task NotHeldWhenItsOwnIdIsReservedForItsOwners() =>
        await IsNotHeld(await Release(Search().Reserve("Acme.Widget.Extras", "newcomer"), "Acme.Widget.Extras", "newcomer"));

    // The search leaves out a package whose versions are all unlisted, and who owns it today is then
    // not known
    [Test]
    public async Task NotHeldWhenTheSearchDoesNotListIt() =>
        await IsNotHeld(await Release(new FakeOwnerSearch().Reserve("Acme.Widget", "acme"), "Acme.Widget.Extras", "newcomer"));

    [Test]
    public async Task NotHeldWhenNothingIsLookedUp() =>
        await IsNotHeld(await Release(null, "Acme.Widget.Extras", "newcomer"));

    [Test]
    public async Task TheNearestReservedPackageIsTheOneTheNameClaims()
    {
        // Acme.Widget.Extras is the newcomer's own, by nuget.org's word, so what is further up is not asked
        var own = Search()
            .Reserve("Acme.Widget.Extras", "newcomer")
            .List("Acme.Widget.Extras.Themes", "newcomer");

        // Acme.Widget.Extras is reserved for nobody, and so claims nothing. Acme.Widget is what is claimed.
        var further = Search()
            .List("Acme.Widget.Extras.Themes", "newcomer");

        await IsNotHeld(await Release(own, "Acme.Widget.Extras.Themes", "newcomer"));
        var release = await Release(further, "Acme.Widget.Extras.Themes", "newcomer");
        await Assert
            .That(release.Findings.Single().Message)
            .IsEqualTo("the id starts with Acme.Widget. but the package is not owned by anyone who owns Acme.Widget (owners: newcomer)");
    }

    [Test]
    public async Task AnAddedOwnerThatAlreadyPublishesWithTheOthers()
    {
        var search = new FakeOwnerSearch()
            .List("Acme.Widget", "acme", "newcomer")
            .List("Acme.Gadget", "Acme", "newcomer");

        await Verify(await Release(search, "Acme.Widget", ["acme"], ["acme", "newcomer"]));
    }

    // Owning this package with them is what the finding is about, and is not counted
    [Test]
    public async Task AnAddedOwnerThatPublishesNothingElseWithTheOthers()
    {
        var search = new FakeOwnerSearch()
            .List("Acme.Widget", "acme", "newcomer")
            .List("Elsewhere.Tool", "newcomer");

        var release = await Release(search, "Acme.Widget", ["acme"], ["acme", "newcomer"]);

        await Assert.That(release.Verdict).IsEqualTo(ReleaseVerdict.Hold);
        await Assert
            .That(release.Findings.Single().Message)
            .IsEqualTo("owner added since 1.0.0: newcomer (owns no other package with an existing owner)");
    }

    [Test]
    public async Task AnAddedOwnerThereIsNoTellingFor()
    {
        var search = new FakeOwnerSearch()
            .List("Acme.Widget", "acme", "newcomer")
            .TooManyToList("newcomer");

        var release = await Release(search, "Acme.Widget", ["acme"], ["acme", "newcomer"]);

        await Assert.That(release.Findings.Single().Message).IsEqualTo("owner added since 1.0.0: newcomer");
    }

    [Test]
    public async Task AnAddedOwnerWhenNothingIsLookedUp()
    {
        var release = await Release(null, "Acme.Widget", ["acme"], ["acme", "newcomer"]);

        await Assert.That(release.Findings.Single().Message).IsEqualTo("owner added since 1.0.0: newcomer");
    }

    [Test]
    public async Task EachAddedOwnerIsSaidForItself()
    {
        var search = new FakeOwnerSearch()
            .List("Acme.Gadget", "acme", "colleague")
            .List("Elsewhere.Tool", "newcomer");

        var release = await Release(search, "Acme.Widget", ["acme"], ["acme", "colleague", "newcomer"]);

        await Assert
            .That(release.Findings.Single().Message)
            .IsEqualTo("owner added since 1.0.0: colleague (also owns other packages with an existing owner), newcomer (owns no other package with an existing owner)");
    }

    // With nobody left of those who owned it, there is nobody for a new owner to have been publishing with
    [Test]
    public async Task WhenEveryOwnerIsReplacedNothingIsAskedOfTheNewOnes()
    {
        var search = new FakeOwnerSearch()
            .List("Acme.Gadget", "acme", "newcomer");

        var release = await Release(search, "Acme.Widget", ["acme"], ["newcomer"]);

        await Verify(
            new
            {
                release.Findings,
                asked = search.Asked.ToList()
            });
    }

    const string page =
        """
        {
          "totalHits": 4,
          "data": [
            {
              "id": "Acme.Widget",
              "version": "1.0.1",
              "owners": ["acme", "acme-build"],
              "verified": true
            },
            {
              "id": "Acme.Gadget",
              "owners": "acme",
              "verified": false
            },
            {
              "id": "Acme.Orphan"
            },
            {
              "version": "1.0.0"
            }
          ]
        }
        """;

    [Test]
    public async Task ReadsWhatTheSearchAnswers()
    {
        using var document = JsonDocument.Parse(page);

        await Verify(SearchResults.Read(document.RootElement));
    }

    // An answer in another shape is not an account with no packages
    [Test]
    public async Task AnAnswerThatIsNotAListOfPackages()
    {
        using var document = JsonDocument.Parse("""{ "error": "busy" }""");
        var root = document.RootElement;

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Task.Run(() => SearchResults.Read(root)));

        await Verify(exception!.Message);
    }

    // An account with this many packages, of which the search lists so many. Those numbered are owned
    // together with acme.
    static async Task<string> OwnsWithAcme(int count, int listed, params int[] shared)
    {
        var asked = 0;
        var all = Enumerable
            .Range(0, count)
            .Select(_ => new PackageListing($"Pack.{_}", shared.Contains(_) ? ["newcomer", "acme"] : ["newcomer"], false))
            .ToList();

        Task<SearchResults> Page(int skip, int take)
        {
            asked++;
            IReadOnlyList<PackageListing> packages = all
                .Take(listed)
                .Skip(skip)
                .Take(take)
                .ToList();
            return Task.FromResult(new SearchResults(count, packages));
        }

        var answer = await SearchResults.OwnsWith(Page, ["Acme"], "Pack.0");
        var said = answer switch
        {
            true => "yes",
            false => "no",
            null => "no telling"
        };
        return $"{said}, having asked {asked} times";
    }

    [Test]
    public async Task WhetherAnAccountOwnsAnythingWithTheOthers() =>
        await Verify(
            new
            {
                aFewAndNoneShared = await OwnsWithAcme(40, 40),
                aFewAndOneShared = await OwnsWithAcme(40, 40, 7),
                // The package the question is asked for is not counted
                onlyThePackageItself = await OwnsWithAcme(40, 40, 0),
                manyAndNoneShared = await OwnsWithAcme(2500, 2500),
                manyAndOneSharedFarDown = await OwnsWithAcme(2500, 2500, 2400),
                // The search lists nothing past the 4000th
                moreThanAreListedAndNoneShared = await OwnsWithAcme(9650, 4000),
                moreThanAreListedAndOneShared = await OwnsWithAcme(9650, 4000, 3999),
                // It says there are more and does not give them
                cutShort = await OwnsWithAcme(500, 60)
            });
}
