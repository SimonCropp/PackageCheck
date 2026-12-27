namespace PackageCheck;

/// <summary>
/// What is true of one published version, read from the package itself. A version never changes once
/// published, so these are computed once and cached.
/// </summary>
public record PackageFacts
{
    public required string Id { get; init; }

    public required string Version { get; init; }

    public string? License { get; init; }

    public string? Repository { get; init; }

    public string? Commit { get; init; }

    public IReadOnlyList<string> PackageTypes { get; init; } = [];

    /// <summary>
    /// Ids of every package depended on, for any target framework.
    /// </summary>
    public IReadOnlyList<string> Dependencies { get; init; } = [];

    /// <summary>
    /// The nuget.org accounts that owned the package when this version was signed by the feed.
    /// </summary>
    public IReadOnlyList<string> Owners { get; init; } = [];

    /// <summary>
    /// Who the author signing certificate was issued to. Null when the author did not sign.
    /// </summary>
    public string? AuthorSigner { get; init; }

    public bool RepositorySigned { get; init; }

    /// <summary>
    /// The ways the package gets code to run while a consuming project is built or installed.
    /// </summary>
    public IReadOnlyList<string> BuildHooks { get; init; } = [];

    /// <summary>
    /// What the package's MSBuild files do beyond setting properties and items.
    /// </summary>
    public IReadOnlyList<string> BuildActions { get; init; } = [];

    /// <summary>
    /// What the assemblies a consuming project references can do: those under lib and runtimes.
    /// </summary>
    public IReadOnlyList<Capability> RuntimeCapabilities { get; init; } = [];

    /// <summary>
    /// What the other assemblies in the package can do: build tasks, analyzers and bundled tools. They
    /// run only when the build, the compiler, or the package's own code starts them.
    /// </summary>
    public IReadOnlyList<Capability> ToolCapabilities { get; init; } = [];

    public bool NativeBinaries { get; init; }

    public bool Obfuscated { get; init; }

    public SourceEvidence Source { get; init; } = new();
}

/// <summary>
/// Evidence tying the shipped assemblies back to source. Counts are over the assemblies a consumer runs,
/// one per target framework copy.
/// </summary>
public record SourceEvidence
{
    public int Assemblies { get; init; }

    public int WithSymbols { get; init; }

    public int SourceLinked { get; init; }

    public int Deterministic { get; init; }

    /// <summary>
    /// Assemblies whose Source Link names the commit the package declares.
    /// </summary>
    public int MatchingCommit { get; init; }

    public string? SourceLinkRepository { get; init; }
}

static class BuildHook
{
    public const string MsBuildFiles = "MSBuild files";
    public const string MsBuildTasks = "MSBuild tasks";
    public const string MsBuildSdk = "MSBuild SDK";
    public const string Analyzers = "analyzers";
    public const string InstallScripts = "install scripts";
    public const string SourceFiles = "source files";
}

static class BuildAction
{
    public const string RunsCommands = "run commands";
    public const string DownloadsFiles = "download files";
    public const string InlineCode = "compile inline code";
}
