namespace PackageCheck;

/// <summary>
/// github.com, through its REST API. Without a token GitHub allows 60 requests an hour from one address,
/// which is enough for a small repository and not for many.
/// </summary>
public sealed class GitHubSourceHost :
    ISourceHost,
    IDisposable
{
    const string api = "https://api.github.com";
    const string cacheShape = "github-1";

    readonly CachedHttp http;
    readonly bool hasToken;
    readonly string? cacheDirectory;
    readonly ConcurrentDictionary<string, Lazy<Task<RepositoryState>>> repositories = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, Lazy<Task<bool>>> commits = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="token">A GitHub token. It needs no scopes: only public repositories are asked about.</param>
    /// <param name="cacheDirectory">
    /// Where to keep what GitHub said. What it said about a repository is used for an hour, and after
    /// that GitHub is asked only whether it still holds. A commit that exists goes on existing, so it is
    /// asked about once.
    /// </param>
    public GitHubSourceHost(string? token = null, string? cacheDirectory = null) :
        this(
            // Redirects are followed by hand: left to the handler, the token is dropped on the way
            new SocketsHttpHandler
            {
                AllowAutoRedirect = false
            },
            token,
            cacheDirectory)
    {
    }

    internal GitHubSourceHost(HttpMessageHandler handler, string? token, string? cacheDirectory)
    {
        // GitHub says an answer is good for a minute. Whether a repository is archived, hidden or gone
        // changes rarely, and an hour is what GitHub's request limit takes to come back, so within
        // the hour a run over the same repositories spends none of it.
        http = new(handler, cacheDirectory, "github", minFreshness: TimeSpan.FromHours(1));
        hasToken = !string.IsNullOrWhiteSpace(token);
        foreach (var client in new[] { http.Cached, http.Direct })
        {
            client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
            if (hasToken)
            {
                client.DefaultRequestHeaders.Authorization = new("Bearer", token!.Trim());
            }
        }

        this.cacheDirectory = cacheDirectory == null ? null : Path.Combine(cacheDirectory, cacheShape);
    }

    public async Task<RepositoryState?> GetRepository(string url, Cancel cancel = default)
    {
        if (RepositoryUrl.GitHub(url) is not (var owner, var name))
        {
            return null;
        }

        return await repositories.GetOrAdd($"{owner}/{name}", _ => new(() => LoadRepository(owner, name, cancel))).Value;
    }

    async Task<RepositoryState> LoadRepository(string owner, string name, Cancel cancel)
    {
        // No repository has a name like this, so there is nothing to ask
        if (!IsName(owner) || !IsName(name))
        {
            return new(false, false);
        }

        var path = $"/repos/{owner}/{name}";
        // GitHub says its answer depends on the token, so an answer is kept for each token asked with.
        // What tells them apart on disk is a hash, not the token.
        using var response = await Send(http.Cached, path, "application/vnd.github+json", cancel);
        if (IsMissing(response))
        {
            return new(false, false);
        }

        await EnsureAnswered(response, path, cancel);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
        var root = document.RootElement;
        // A token can see private repositories that others cannot. The answer has to be the same for everyone.
        var isPrivate = root.TryGetProperty("private", out var privacy) && privacy.ValueKind == JsonValueKind.True;
        var archived = root.TryGetProperty("archived", out var archive) && archive.ValueKind == JsonValueKind.True;
        return new(!isPrivate, archived);
    }

    public async Task<bool?> HasCommit(string url, string commit, Cancel cancel = default)
    {
        if (RepositoryUrl.GitHub(url) is not (var owner, var name))
        {
            return null;
        }

        commit = commit.Trim();
        if (!IsName(owner) || !IsName(name) || !IsCommitId(commit))
        {
            return false;
        }

        return await commits.GetOrAdd($"{owner}/{name}/{commit}", _ => new(() => LoadCommit(owner, name, commit, cancel))).Value;
    }

    async Task<bool> LoadCommit(string owner, string name, string commit, Cancel cancel)
    {
        var marker = cacheDirectory == null
            ? null
            : Path.Combine(cacheDirectory, owner.ToLowerInvariant(), name.ToLowerInvariant(), commit.ToLowerInvariant());
        if (marker != null && File.Exists(marker))
        {
            return true;
        }

        var path = $"/repos/{owner}/{name}/commits/{commit}";
        // This media type answers with the commit id alone, not the commit and every file it touched.
        // The marker is all that is kept of it.
        using var response = await Send(http.Direct, path, "application/vnd.github.sha", cancel);
        if (IsMissing(response) ||
            response.StatusCode is System.Net.HttpStatusCode.UnprocessableEntity or System.Net.HttpStatusCode.Conflict)
        {
            return false;
        }

        await EnsureAnswered(response, path, cancel);
        if (marker != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            await File.WriteAllBytesAsync(marker, [], cancel);
        }

        return true;
    }

    static async Task<HttpResponseMessage> Send(HttpClient client, string path, string accept, Cancel cancel)
    {
        var address = new Uri($"{api}{path}");
        for (var hop = 0;; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Accept.ParseAdd(accept);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            // A renamed or transferred repository answers with where it went
            if ((int) response.StatusCode is 301 or 302 or 307 or 308 &&
                hop < 5 &&
                response.Headers.Location is { } location)
            {
                var next = location.IsAbsoluteUri ? location : new(address, location);
                // The token goes to GitHub's API and nowhere else
                if (next.Scheme == Uri.UriSchemeHttps && next.Host == address.Host)
                {
                    response.Dispose();
                    address = next;
                    continue;
                }
            }

            return response;
        }
    }

    static bool IsMissing(HttpResponseMessage response) =>
        (int) response.StatusCode is 404 or 410 or 451;

    async Task EnsureAnswered(HttpResponseMessage response, string path, Cancel cancel)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var status = (int) response.StatusCode;
        if (status == 401)
        {
            throw new SourceHostException("GitHub did not accept the token (401). Check GITHUB_TOKEN.");
        }

        if (status is 403 or 429)
        {
            var body = await response.Content.ReadAsStringAsync(cancel);
            var spent = response.Headers.TryGetValues("x-ratelimit-remaining", out var remaining) && remaining.FirstOrDefault() == "0";
            if (spent || response.Headers.RetryAfter != null || body.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
            {
                throw new SourceHostException(
                    hasToken
                        ? "GitHub's request limit for this token was reached. Run again later."
                        : "GitHub's limit for requests without a token was reached. Set GITHUB_TOKEN, sign in with the GitHub CLI (gh auth login), or pass --no-github.");
            }
        }

        throw new SourceHostException($"GitHub answered {status} for {path}");
    }

    // Owner and repository names on GitHub: letters, digits, dot, dash and underscore
    static bool IsName(string value) =>
        value.Length is > 0 and <= 100 &&
        value != "." &&
        value != ".." &&
        value.All(_ => char.IsAsciiLetterOrDigit(_) || _ is '.' or '-' or '_');

    static bool IsCommitId(string value) =>
        value.Length is >= 7 and <= 64 &&
        value.All(char.IsAsciiHexDigit);

    public void Dispose() =>
        http.Dispose();
}
