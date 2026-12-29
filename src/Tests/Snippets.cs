/// <summary>
/// The code the readme shows. It is compiled with the tests, so the readme cannot drift from the library.
/// </summary>
public class Snippets
{
    // Asks nuget.org, GitHub and the malware list for real, and keeps what it reads in the user profile,
    // so it runs only when asked for by name
    [Test]
    [Explicit]
    public async Task CheckAPackage()
    {
        #region CheckAPackage

        var directory = FactsCache.DefaultDirectory;
        using var feed = new NuGetFeed(cacheDirectory: directory);
        var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        using var gitHub = new GitHubSourceHost(token, directory);
        using var malware = new OpenSsfMalwareList(directory);
        var owners = new MalwareOwners(malware, feed, directory);
        var checker = new PackageChecker(
            feed,
            FactsCache.Default,
            host: gitHub,
            malware: malware,
            malwareOwners: owners,
            ownerSearch: feed);

        var measure = await checker.Check("Serilog.Sinks.File", "8.0.0");

        Console.WriteLine(measure.Release.Verdict);
        foreach (var finding in measure.Release.Findings)
        {
            Console.WriteLine($"{finding.Rule}: {finding.Message}");
        }

        #endregion
    }

    // Asks npm and the malware list for real, the first time for a file of over two hundred megabytes
    [Test]
    [Explicit]
    public async Task CheckAnNpmPackage()
    {
        #region CheckAnNpmPackage

        var directory = FactsCache.DefaultDirectory;
        using var feed = new NpmFeed(directory);
        using var malware = new NpmMalwareList(directory);
        var owners = new NpmMalwareOwners(malware, feed);
        var checker = new PackageChecker(
            feed,
            FactsCache.Default,
            malware: malware,
            malwareOwners: owners,
            ownerSearch: feed);

        var measure = await checker.Check("vite", "8.4.6");

        #endregion

        Console.WriteLine(measure.Release.Verdict);
    }

    const string quietSource = "public class Widget { public int Add(int left, int right) => left + right; }";

    static byte[] Package(string id, string version) =>
        PackageFactory.Create(
            id,
            version,
            PackageFactory.SourceMetadata,
            ($"lib/net8.0/{id}.dll", Compiler.Compile(quietSource, id)));

    // Nothing here leaves the machine, so unlike the example above this one runs with the other tests.
    // The checker is made inside the example and so has the system clock. The releases are dated from
    // today for that reason: how long ago they were made is then the same on any day this runs.
    [Test]
    public async Task KeepASnapshot()
    {
        using var directory = new TempDirectory();
        var repository = directory.Path;
        var today = DateTimeOffset.UtcNow;
        var feed = new FakeFeed()
            .Add("Acme.Widget", "1.0.0", today.AddDays(-400), Package("Acme.Widget", "1.0.0"))
            .Add("Acme.Widget", "1.0.1", today.AddDays(-20), Package("Acme.Widget", "1.0.1"))
            .Add("Acme.Gadget", "2.0.0", today.AddDays(-20), Package("Acme.Gadget", "2.0.0"));
        var malware = new FakeMalwareList()
            .Add("MAL-2024-11505", "Acme.Widget", "1.0.1")
            .Add("MAL-2025-6", "Acme.Gadget", "2.0.0");

        #region KeepASnapshot

        // One report is set aside, for a package judged wrongly listed
        var exemptions = new MalwareExemptions(malware, ["MAL-2024-11505"]);
        var checker = new PackageChecker(feed, malware: exemptions);
        PackageMeasure[] measures =
        [
            await checker.Check("Acme.Widget", "1.0.1"),
            await checker.Check("Acme.Gadget", "2.0.0")
        ];

        // Compared with the verified file, and kept beside it when it differs
        var path = Path.Combine(repository, SnapshotStore.DefaultFileName);
        var text = SnapshotRenderer.Render(measures);
        var result = await SnapshotStore.Compare(path, text, accept: false);
        foreach (var change in result.Changes)
        {
            Console.WriteLine(change);
        }

        // What no snapshot makes acceptable: a package on the malware list
        foreach (var measure in measures)
        {
            foreach (var finding in measure.MalwareFindings())
            {
                Console.WriteLine($"{measure.Id}: {finding.Message}");
            }
        }

        #endregion

        await Verify(
                new
                {
                    result.Outcome,
                    result.IsFirst,
                    result.Changes,
                    received = Path.GetFileName(result.ReceivedPath),
                    setAside = exemptions.Used,
                    listed = measures.SelectMany(_ => _.MalwareFindings().Select(finding => $"{_.Id}: {finding.Message}"))
                })
            .AppendContentAsFile(await File.ReadAllTextAsync(result.ReceivedPath!), "md", "snapshot");
    }
}
