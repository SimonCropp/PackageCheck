namespace PackageCheck;

/// <summary>
/// The address of a source repository, in one spelling. Packages name the same repository as
/// git://host/owner/name, git@host:owner/name.git and https://host/owner/name/, and a difference in
/// spelling is not a difference in repository.
/// </summary>
public static class RepositoryUrl
{
    static readonly string[] schemes = ["https", "http", "git", "ssh"];

    public static string? Normalize(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        url = url.Trim();
        if (url.StartsWith("git+", StringComparison.OrdinalIgnoreCase))
        {
            url = url[4..];
        }

        // The scp form git uses over ssh: git@github.com:owner/name.git
        var at = url.IndexOf('@');
        var colon = url.IndexOf(':', at + 1);
        if (at > 0 && colon > at && !url.Contains("://", StringComparison.Ordinal))
        {
            url = $"https://{url[(at + 1)..colon]}/{url[(colon + 1)..]}";
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Host.Length == 0 ||
            !schemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            return TrimGit(url.TrimEnd('/'));
        }

        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            host = host[4..];
        }

        var segments = TrimGit(uri.AbsolutePath.Trim('/')).Split('/', StringSplitOptions.RemoveEmptyEntries);
        // On GitHub a repository is owner/name. Anything after that points inside it.
        if (host == "github.com")
        {
            return segments.Length == 0 ? "https://github.com" : $"https://github.com/{string.Join('/', segments.Take(2))}";
        }

        // Elsewhere the port and the query can be part of the address: a redirect link is all query
        var port = uri.IsDefaultPort ? "" : $":{uri.Port}";
        var path = segments.Length == 0 ? "" : $"/{string.Join('/', segments)}";
        return $"https://{host}{port}{path}{uri.Query}";
    }

    /// <summary>
    /// The owner and name of a repository on github.com, or null when the address is not one.
    /// </summary>
    public static (string Owner, string Name)? GitHub(string? url)
    {
        if (Normalize(url) is not { } normalized ||
            !Uri.TryCreate(normalized, UriKind.Absolute, out var uri) ||
            uri.Host != "github.com")
        {
            return null;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length == 2 ? (segments[0], segments[1]) : null;
    }

    static string TrimGit(string value) =>
        value.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? value[..^4] : value;
}
