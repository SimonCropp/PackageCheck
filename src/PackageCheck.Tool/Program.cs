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

var directory = options.NoCache ? null : FactsCache.DefaultDirectory;
using var feed = new NuGetFeed(cacheDirectory: directory);
using var npm = new NpmFeed(directory);
using var source = new CancelSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    source.Cancel();
};

using var gitHub = options.NoGitHub
    ? null
    : new GitHubSourceHost(GitHubToken.Find(), directory);

using var malware = options.NoMalwareList
    ? null
    : new OpenSsfMalwareList(directory);

using var npmMalware = options.NoMalwareList
    ? null
    : new NpmMalwareList(directory);

try
{
    PackageSource[] sources =
    [
        new(feed, malware, _ => new MalwareOwners(_, feed, directory), feed),
        new(npm, npmMalware, _ => new NpmMalwareOwners(_, npm), npm)
    ];
    var runner = new Runner(sources, options.NoCache ? null : FactsCache.Default, Console.Out, host: gitHub);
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
