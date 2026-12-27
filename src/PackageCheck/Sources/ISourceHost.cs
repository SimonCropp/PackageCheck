namespace PackageCheck;

/// <summary>
/// What the host of a source repository says about it today.
/// </summary>
/// <param name="Public">False when the host has no such repository that anyone can read.</param>
/// <param name="Archived">The owner has made the repository read-only.</param>
public record RepositoryState(bool Public, bool Archived);

/// <summary>
/// The place source repositories are hosted, asked whether what a package says about its source is so.
/// </summary>
public interface ISourceHost
{
    /// <summary>
    /// The state of a repository, or null when the address is not on a host this can ask.
    /// </summary>
    Task<RepositoryState?> GetRepository(string url, Cancel cancel = default);

    /// <summary>
    /// Whether the host has the commit under that repository, or null when the address is not on a host
    /// this can ask.
    /// </summary>
    Task<bool?> HasCommit(string url, string commit, Cancel cancel = default);
}

/// <summary>
/// The host could not be asked. Not an answer about any repository.
/// </summary>
public class SourceHostException(string message) :
    Exception(message);

/// <summary>
/// What the host said about the repository and commit one version names.
/// </summary>
record SourceCheck(RepositoryState Repository, bool CommitFound);
