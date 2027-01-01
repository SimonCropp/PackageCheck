/// <summary>
/// A feed held in memory. Versions are returned in the order they were added.
/// </summary>
class FakeFeed :
    IPackageFeed
{
    readonly Dictionary<string, List<(VersionInfo Info, byte[]? Package)>> packages = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="info">What the feed says about the version.</param>
    /// <param name="package">The .nupkg, or null for a version whose content cannot be had.</param>
    public FakeFeed Add(string id, VersionInfo info, byte[]? package)
    {
        if (!packages.TryGetValue(id, out var versions))
        {
            packages[id] = versions = [];
        }

        versions.Add((info, package));
        return this;
    }

    public FakeFeed Add(string id, string version, DateTimeOffset published, byte[]? package) =>
        Add(id, new(version, published, true), package);

    /// <summary>
    /// When set, runs before the feed says which versions a package has or who owns it, with the id it
    /// was asked about and the token it was given.
    /// </summary>
    public Func<string, Cancel, Task>? Answering { get; set; }

    public async Task<IReadOnlyList<VersionInfo>> GetVersions(string id, Cancel cancel = default)
    {
        if (Answering != null)
        {
            await Answering(id, cancel);
        }

        return packages.TryGetValue(id, out var found)
            ? found.Select(_ => _.Info).ToList()
            : [];
    }

    /// <summary>
    /// Every package that was asked for, whether or not there was one to give.
    /// </summary>
    public ConcurrentQueue<string> Opened { get; } = new();

    public Task<Stream?> OpenPackage(string id, string version, Cancel cancel = default)
    {
        Opened.Enqueue($"{id} {version}");
        Stream? stream = null;
        if (packages.TryGetValue(id, out var versions) &&
            versions.FirstOrDefault(_ => _.Info.Version == version).Package is { } package)
        {
            stream = new MemoryStream(package);
        }

        return Task.FromResult(stream);
    }

    public async Task<string?> GetRepository(string id, string version, Cancel cancel = default)
    {
        if (!packages.TryGetValue(id, out var versions) ||
            versions.FirstOrDefault(_ => _.Info.Version == version).Package is not { } package)
        {
            return null;
        }

        var facts = await PackageFactory.Inspect(package);
        return facts.Repository;
    }

    public Task<long?> GetPackageSize(string id, string version, Cancel cancel = default)
    {
        long? size = null;
        if (packages.TryGetValue(id, out var versions) &&
            versions.FirstOrDefault(_ => _.Info.Version == version).Package is { } package)
        {
            size = package.Length;
        }

        return Task.FromResult(size);
    }

    public Task<Stream?> OpenSymbols(string id, string version, Cancel cancel = default) =>
        Task.FromResult<Stream?>(null);

    readonly Dictionary<string, PackageOwners> owners = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Says who owns a package today. A package that has not been given owners is one the feed does
    /// not have when it is asked who owns it. The id is spelled here as the feed spells it, however it
    /// is asked for.
    /// </summary>
    public FakeFeed Own(string id, params string[] names)
    {
        owners[id] = new(id, names);
        return this;
    }

    /// <summary>
    /// Takes a package off the feed, as far as who owns it goes.
    /// </summary>
    public FakeFeed Disown(string id)
    {
        owners.Remove(id);
        return this;
    }

    /// <summary>
    /// Every package whose owners were asked for.
    /// </summary>
    public ConcurrentQueue<string> OwnersAsked { get; } = new();

    /// <summary>
    /// When set, asking who owns a package fails with this.
    /// </summary>
    public Exception? OwnersFailure { get; set; }

    public async Task<PackageOwners?> GetOwners(string id, Cancel cancel = default)
    {
        OwnersAsked.Enqueue(id);
        if (OwnersFailure != null)
        {
            throw OwnersFailure;
        }

        if (Answering != null)
        {
            await Answering(id, cancel);
        }

        return owners.GetValueOrDefault(id);
    }
}

class FixedTime(DateTimeOffset now) :
    TimeProvider
{
    public override DateTimeOffset GetUtcNow() =>
        now;
}

/// <summary>
/// A directory under the system temp folder that is removed when disposed.
/// </summary>
sealed class TempDirectory :
    IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("PackageCheckTests").FullName;

    public string Write(string relativePath, string content)
    {
        var path = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>
    /// Makes a child directory look like a git repository.
    /// </summary>
    public string AddRepository(string name)
    {
        var path = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.Combine(path, ".git"));
        return path;
    }

    public void Dispose() =>
        Directory.Delete(Path, true);
}
