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
}
