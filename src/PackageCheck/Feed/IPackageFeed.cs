namespace PackageCheck;

/// <summary>
/// Where packages and what is known about their versions come from.
/// </summary>
public interface IPackageFeed
{
    /// <summary>
    /// The kind of package the feed has.
    /// </summary>
    Ecosystem Ecosystem => Ecosystem.NuGet;

    /// <summary>
    /// Every version the feed has of a package, lowest first. Empty when the feed has no such package.
    /// </summary>
    Task<IReadOnlyList<VersionInfo>> GetVersions(string id, Cancel cancel = default);

    /// <summary>
    /// A seekable stream over the package file, or null when the feed does not have it.
    /// </summary>
    Task<Stream?> OpenPackage(string id, string version, Cancel cancel = default);

    /// <summary>
    /// The source repository a version names, in the spelling <see cref="RepositoryUrl.Normalize"/> gives,
    /// without reading the whole package. Null when it names none or the feed does not have the version.
    /// </summary>
    Task<string?> GetRepository(string id, string version, Cancel cancel = default);

    /// <summary>
    /// The size of the package file in bytes, or null when the feed does not have it or does not say.
    /// </summary>
    Task<long?> GetPackageSize(string id, string version, Cancel cancel = default);

    /// <summary>
    /// A seekable stream over the symbols published beside the package, or null when none were.
    /// </summary>
    Task<Stream?> OpenSymbols(string id, string version, Cancel cancel = default);

    /// <summary>
    /// Who owns the package on the feed today, without reading the package. Null when the feed has no
    /// such package.
    /// </summary>
    Task<PackageOwners?> GetOwners(string id, Cancel cancel = default);

    /// <summary>
    /// Reads one version and reports what is in it, or null when the feed does not have it.
    /// </summary>
    async Task<PackageFacts?> ReadFacts(string id, string version, Cancel cancel = default)
    {
        await using var package = await OpenPackage(id, version, cancel);
        if (package == null)
        {
            return null;
        }

        return await PackageInspector.Inspect(package, () => OpenSymbols(id, version, cancel), cancel);
    }

    /// <summary>
    /// Whether the feed's file for a version is the one with a given hash, written as "algorithm-base64". False when
    /// the feed cannot tell without fetching the file.
    /// </summary>
    Task<bool> HasFile(string id, string version, string hash, Cancel cancel = default) =>
        Task.FromResult(false);
}

/// <summary>
/// Who owns a package on the feed today.
/// </summary>
/// <param name="Id">
/// The package id as the feed spells it, which need not be how it was asked for. Where the feed does not
/// say, the id as it was asked for.
/// </param>
/// <param name="Owners">The owners. Empty when the feed has the package and does not say who owns it.</param>
public record PackageOwners(string Id, IReadOnlyList<string> Owners);
