namespace PackageCheck;

/// <summary>
/// Where packages and what is known about their versions come from.
/// </summary>
public interface IPackageFeed
{
    /// <summary>
    /// Every version the feed has of a package, lowest first. Empty when the feed has no such package.
    /// </summary>
    Task<IReadOnlyList<VersionInfo>> GetVersions(string id, Cancel cancel = default);

    /// <summary>
    /// A seekable stream over the .nupkg, or null when the feed does not have it.
    /// </summary>
    Task<Stream?> OpenPackage(string id, string version, Cancel cancel = default);

    /// <summary>
    /// The source repository a version names, in the spelling <see cref="RepositoryUrl.Normalize"/> gives,
    /// without reading the whole package. Null when it names none or the feed does not have the version.
    /// </summary>
    Task<string?> GetRepository(string id, string version, Cancel cancel = default);

    /// <summary>
    /// The size of the .nupkg in bytes, or null when the feed does not have it or does not say.
    /// </summary>
    Task<long?> GetPackageSize(string id, string version, Cancel cancel = default);

    /// <summary>
    /// A seekable stream over the .snupkg, or null when none was published.
    /// </summary>
    Task<Stream?> OpenSymbols(string id, string version, Cancel cancel = default);

    /// <summary>
    /// Who owns the package on the feed today, without reading the package. Null when the feed has no
    /// such package, and empty when it has the package and does not say who owns it.
    /// </summary>
    Task<IReadOnlyList<string>?> GetOwners(string id, Cancel cancel = default);
}
