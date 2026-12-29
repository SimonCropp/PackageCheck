/// <summary>
/// A source host held in memory. A repository it has not been told about is one it cannot be asked about.
/// </summary>
class FakeSourceHost :
    ISourceHost
{
    readonly Dictionary<string, RepositoryState> repositories = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> commits = new(StringComparer.OrdinalIgnoreCase);

    public FakeSourceHost Add(string url, RepositoryState state, params string[] commitIds)
    {
        repositories[url] = state;
        foreach (var commit in commitIds)
        {
            commits.Add($"{url}@{commit}");
        }

        return this;
    }

    public Task<RepositoryState?> GetRepository(string url, Cancel cancel = default) =>
        Task.FromResult(repositories.GetValueOrDefault(url));

    public Task<bool?> HasCommit(string url, string commit, Cancel cancel = default) =>
        Task.FromResult<bool?>(repositories.ContainsKey(url) ? commits.Contains($"{url}@{commit}") : null);
}

/// <summary>
/// A source host that cannot be reached.
/// </summary>
class FailingSourceHost(string message) :
    ISourceHost
{
    public Task<RepositoryState?> GetRepository(string url, Cancel cancel = default) =>
        throw new SourceHostException(message);

    public Task<bool?> HasCommit(string url, string commit, Cancel cancel = default) =>
        throw new SourceHostException(message);
}

/// <summary>
/// Answers HTTP requests from a table, and keeps what was asked.
/// </summary>
class FakeHttp :
    HttpMessageHandler
{
    readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> answers = new(StringComparer.Ordinal);

    public List<string> Requests { get; } = [];

    public FakeHttp Add(string url, System.Net.HttpStatusCode status, string body = "", params (string Name, string Value)[] headers)
    {
        answers[url] = _ =>
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body)
            };
            foreach (var (name, value) in headers)
            {
                response.Headers.TryAddWithoutValidation(name, value);
            }

            return response;
        };
        return this;
    }

    /// <summary>
    /// Serves a file the way a static host does: whole, with a tag, and as "not modified" to a request
    /// that already holds the content the tag names.
    /// </summary>
    public FakeHttp AddFile(string url, byte[] content, string? tag)
    {
        answers[url] = _ =>
        {
            if (tag != null &&
                _.Headers.TryGetValues("If-None-Match", out var held) &&
                held.Contains(tag))
            {
                return new(System.Net.HttpStatusCode.NotModified);
            }

            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content)
            };
            if (tag != null)
            {
                response.Headers.TryAddWithoutValidation("ETag", tag);
            }

            return response;
        };
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
    {
        var url = request.RequestUri!.AbsoluteUri;
        var authorization = request.Headers.Authorization == null ? "no token" : "token";
        var held = request.Headers.TryGetValues("If-None-Match", out var tags) ? $", unless still {string.Join(" ", tags)}" : "";
        lock (Requests)
        {
            Requests.Add($"{request.Method} {url} ({authorization}, accepts {request.Headers.Accept}{held})");
        }

        var response = answers.TryGetValue(url, out var answer)
            ? answer(request)
            : new(System.Net.HttpStatusCode.NotFound);
        return Task.FromResult(response);
    }
}
