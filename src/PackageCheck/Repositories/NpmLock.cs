namespace PackageCheck;

/// <summary>
/// One package a lock file settled on.
/// </summary>
/// <param name="Id">The package, whatever name the repository knows it by.</param>
/// <param name="Version">The version, or for one fetched by its commit a version made out of that.</param>
record LockedPackage(string Id, string Version)
{
    /// <summary>
    /// Where the package is fetched from when that is not npm.
    /// </summary>
    public string? Source { get; init; }

    /// <summary>
    /// What the lock file says the package file hashes to, as "algorithm-base64".
    /// </summary>
    public string? Hash { get; init; }

    /// <summary>
    /// True for something that is part of the repository.
    /// </summary>
    public bool Local { get; init; }

    // Yarn has an address of its own that leads to npm
    static readonly string[] npmHosts = ["registry.npmjs.org", "registry.yarnpkg.com"];

    /// <param name="id">The package.</param>
    /// <param name="version">The version. Null when the lock file does not say.</param>
    /// <param name="address">
    /// Where the lock file says the package is fetched from. Null or empty when it does not say, which it
    /// leaves out for the registry the repository normally uses.
    /// </param>
    /// <param name="hash">What the package file hashes to.</param>
    public static LockedPackage From(string id, string? version, string? address, string? hash)
    {
        address = address?.Trim();
        if (version != null && (string.IsNullOrEmpty(address) || IsNpm(address)))
        {
            return new(id, version);
        }

        address ??= "";
        if (NpmSpec.Parse(id, address).Kind == NpmSpecKind.Local)
        {
            return new(id, version ?? "0.0.0")
            {
                Local = true
            };
        }

        return new(id, version ?? VersionFrom(address))
        {
            Source = NpmSpec.Place(address),
            Hash = hash
        };
    }

    static bool IsNpm(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        npmHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    // The commit is what tells one state of the source from another, and it is always the last thing in
    // the address
    static string VersionFrom(string address)
    {
        var start = address.LastIndexOfAny(['#', '/', '=', ':']) + 1;
        var commit = address[start..];
        if (commit.Length >= 7 && commit.All(char.IsAsciiHexDigit))
        {
            return $"0.0.0-g{commit[..7].ToLowerInvariant()}";
        }

        return "0.0.0";
    }

    /// <summary>
    /// The version as every package manager means it, or null for anything that is not one exact version.
    /// </summary>
    public static string? Exact(string? version)
    {
        if (version != null && NpmSpec.Parse("", version) is {Kind: NpmSpecKind.Exact, Value: var exact})
        {
            return exact;
        }

        return null;
    }
}

/// <summary>
/// What a package manager wrote down about which version of each package it chose.
/// </summary>
abstract class NpmLock
{
    static readonly (string File, Func<string, NpmLock?> Read)[] formats =
    [
        ("npm-shrinkwrap.json", PackageLock.Read),
        ("package-lock.json", PackageLock.Read),
        ("bun.lock", BunLock.Read),
        ("pnpm-lock.yaml", PnpmLock.Read),
        ("yarn.lock", YarnLock.Read)
    ];

    public static IEnumerable<string> FileNames => formats.Select(_ => _.File);

    /// <summary>
    /// Reads a lock file. Null when it is not one, or cannot be read.
    /// </summary>
    public static NpmLock? ReadFile(string file)
    {
        var name = Path.GetFileName(file);
        var format = formats.First(_ => _.File.Equals(name, StringComparison.OrdinalIgnoreCase));
        try
        {
            var result = format.Read(File.ReadAllText(file));
            var settings = Path.Combine(Path.GetDirectoryName(file)!, ".yarnrc.yml");
            if (result is YarnLock yarn && File.Exists(settings))
            {
                yarn.ReadCatalogs(File.ReadAllText(settings));
            }

            return result;
        }
        catch (Exception exception) when (exception is JsonException or YamlDotNet.Core.YamlException)
        {
            return null;
        }
    }

    /// <summary>
    /// Everything in the lock file, including what only came in as a dependency.
    /// </summary>
    public abstract IEnumerable<LockedPackage> Packages { get; }

    /// <summary>
    /// Whether the lock file covers a package.json.
    /// </summary>
    /// <param name="project">The folder it is in, from the folder of the lock file. Empty when they share one.</param>
    /// <param name="requests">What it asks for.</param>
    public abstract bool Covers(string project, IReadOnlyList<NpmRequest> requests);

    /// <summary>
    /// What was chosen for one line of a package.json. Null when the lock file has nothing for it.
    /// </summary>
    public abstract LockedPackage? Find(string project, NpmRequest request);
}

/// <summary>
/// One line of a package.json: "lodash": "^4.17.0".
/// </summary>
/// <param name="Name">What the repository calls the package.</param>
/// <param name="Range">What it asks for.</param>
/// <param name="Peer">
/// Whether it says only that something else should bring the package, as a library does.
/// </param>
record NpmRequest(string Name, string Range, bool Peer);
