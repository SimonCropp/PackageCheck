using PackageCheck;

// A package id can hold letters from other alphabets, and those that do are the ones worth seeing exactly
Console.OutputEncoding = Encoding.UTF8;

Options options;
try
{
    options = Options.Parse(args);
}
catch (ArgumentException exception)
{
    Console.Error.WriteLine(exception.Message);
    Console.Error.WriteLine();
    Console.Error.WriteLine(Options.Usage);
    return 2;
}

if (options.Help)
{
    Console.WriteLine(Options.Usage);
    return 0;
}

using var feed = new NuGetFeed(cacheDirectory: options.NoCache ? null : FactsCache.DefaultDirectory);
using var source = new CancelSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    source.Cancel();
};

using var gitHub = options.NoGitHub
    ? null
    : new GitHubSourceHost(GitHubToken.Find(), options.NoCache ? null : FactsCache.DefaultDirectory);

using var malware = options.NoMalwareList
    ? null
    : new OpenSsfMalwareList(options.NoCache ? null : FactsCache.DefaultDirectory);

try
{
    var runner = new Runner(feed, options.NoCache ? null : FactsCache.Default, Console.Out, host: gitHub, malware: malware, ownerSearch: feed);
    return await runner.Run(options, source.Token);
}
catch (OperationCanceledException)
{
    return 130;
}
catch (DirectoryNotFoundException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 2;
}
