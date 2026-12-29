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

    /// <summary>
    /// What is known only of a package from npm. Null for a package from nuget.org.
    /// </summary>
    public NpmFacts? Npm { get; init; }

    /// <summary>
    /// What is known only of a package from nuget.org. Null for a package from npm.
    /// </summary>
    public NuGetFacts? NuGet { get; init; }
}

/// <summary>
/// What decides which of a package's build files reach a project that did not ask for the package itself.
/// </summary>
public record NuGetFacts
{
    /// <summary>
    /// How each dependency is asked for. One that is asked for in different ways for different target
    /// frameworks is here once for each way.
    /// </summary>
    public IReadOnlyList<NuGetRequest> Requests { get; init; } = [];

    /// <summary>
    /// Those of <see cref="PackageFacts.BuildHooks"/> that come from MSBuild files under buildTransitive, or
    /// from files that those import.
    /// </summary>
    public IReadOnlyList<string> TransitiveHooks { get; init; } = [];

    /// <summary>
    /// Those of <see cref="PackageFacts.BuildActions"/> that the same files do.
    /// </summary>
    public IReadOnlyList<string> TransitiveActions { get; init; } = [];
}

/// <param name="Id">The dependency.</param>
/// <param name="Range">The versions that will do, as NuGet writes a range.</param>
/// <param name="Build">
/// Whether its MSBuild files come along. Packing a project leaves them out unless told otherwise.
/// </param>
/// <param name="BuildTransitive">Whether those under buildTransitive come along.</param>
public record NuGetRequest(string Id, string Range, bool Build, bool BuildTransitive);

/// <summary>
/// What npm records about a version that nuget.org has no equivalent of.
/// </summary>
public record NpmFacts
{
    /// <summary>
    /// The build service that published the version under an arrangement the package's owners made with
    /// npm beforehand. Null when an account published it.
    /// </summary>
    public string? TrustedPublisher { get; init; }

    /// <summary>
    /// The account that published the version. Null when a trusted publisher did.
    /// </summary>
    public string? Publisher { get; init; }

    /// <summary>
    /// The signed statement of what the version was built from. Null when it was published without one.
    /// </summary>
    public NpmProvenance? Provenance { get; init; }

    /// <summary>
    /// True when npm lists such a statement for the version and does not have it when asked.
    /// </summary>
    public bool ProvenanceMissing { get; init; }

    /// <summary>
    /// Dependencies that npm does not serve, each with where it is fetched from.
    /// </summary>
    public IReadOnlyList<string> OutsideDependencies { get; init; } = [];

    /// <summary>
    /// Which versions of each dependency are asked for, as the package writes it.
    /// </summary>
    public IReadOnlyDictionary<string, string> Ranges { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// True when some of the code that runs could not be read, so that what the package can do may be more
    /// than is said.
    /// </summary>
    public bool UnreadCode { get; init; }
}

/// <param name="Repository">The repository the version was built from. Null when the statement does not say.</param>
/// <param name="Commit">The commit it was built from. Null when the statement does not say.</param>
/// <param name="NamesPackage">Whether the file the statement is about is the file npm serves.</param>
public record NpmProvenance(string? Repository, string? Commit, bool NamesPackage);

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

    // npm runs these when the package is installed as a dependency
    public const string PreInstall = "preinstall script";
    public const string Install = "install script";
    public const string PostInstall = "postinstall script";
    public const string NativeBuild = "native build";
}

static class BuildAction
{
    public const string RunsCommands = "run commands";
    public const string DownloadsFiles = "download files";
    public const string InlineCode = "compile inline code";
}
