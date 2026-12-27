namespace PackageCheck;

/// <summary>
/// Two clients over one handler. The answers to one are kept on disk between runs by Replicant, which
/// asks again only as far as the server says it has to. The other keeps nothing.
/// Each kind of request has a folder of its own, so that one kind can be dropped without the others.
/// </summary>
sealed class CachedHttp :
    IDisposable
{
    const string shape = "http-1";

    // Replicant has one cache for a folder at a time, so those wanting the same folder share it
    static readonly Lock gate = new();
    static readonly Dictionary<string, (ReplicantCache Cache, int Users)> open = new(StringComparer.OrdinalIgnoreCase);

    readonly string? folder;
    bool disposed;

    /// <summary>
    /// Answers are kept. The same as <see cref="Direct"/> when there is nowhere to keep them.
    /// </summary>
    public HttpClient Cached { get; }

    /// <summary>
    /// Nothing is kept.
    /// </summary>
    public HttpClient Direct { get; }

    /// <param name="handler">What sends the requests. Disposed with this.</param>
    /// <param name="directory">The folder PackageCheck keeps things in. Null to keep nothing.</param>
    /// <param name="name">The folder for this kind of request.</param>
    /// <param name="maxEntries">How many answers to keep. The least recently used go first.</param>
    /// <param name="minFreshness">How long an answer is used without asking, whatever the server says.</param>
    /// <param name="alwaysRevalidate">Ask on every use whether the answer has changed.</param>
    public CachedHttp(
        HttpMessageHandler handler,
        string? directory,
        string name,
        int maxEntries = 1000,
        TimeSpan? minFreshness = null,
        bool alwaysRevalidate = false)
    {
        Direct = new(handler, false);
        if (directory != null)
        {
            var wanted = Path.GetFullPath(Path.Combine(directory, shape, name));
            try
            {
                var cache = Open(wanted, maxEntries);
                folder = wanted;
                Cached = new(new ReplicantHandler(cache, handler, minFreshness: minFreshness, alwaysRevalidate: alwaysRevalidate));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Nowhere to keep anything, which costs requests and nothing else
            }
        }

        Cached ??= new(handler);

        Direct.DefaultRequestHeaders.UserAgent.ParseAdd("PackageCheck");
        Cached.DefaultRequestHeaders.UserAgent.ParseAdd("PackageCheck");
    }

    public bool Keeps => folder != null;

    /// <summary>
    /// Drops everything kept for this kind of request.
    /// </summary>
    public void Purge()
    {
        if (folder == null)
        {
            return;
        }

        lock (gate)
        {
            if (open.TryGetValue(folder, out var shared))
            {
                shared.Cache.Purge();
            }
        }
    }

    static ReplicantCache Open(string folder, int maxEntries)
    {
        lock (gate)
        {
            if (open.TryGetValue(folder, out var shared))
            {
                open[folder] = (shared.Cache, shared.Users + 1);
                return shared.Cache;
            }

            var cache = new ReplicantCache(folder, maxEntries);
            open[folder] = (cache, 1);
            return cache;
        }
    }

    static void Close(string folder)
    {
        lock (gate)
        {
            var (cache, users) = open[folder];
            if (users > 1)
            {
                open[folder] = (cache, users - 1);
                return;
            }

            open.Remove(folder);
            try
            {
                // Replicant does this on a timer, which does not come round in a run this short
                cache.PurgeOld();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Left for the next run to tidy
            }

            cache.Dispose();
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Direct.Dispose();
        // Disposes the handler as well
        Cached.Dispose();
        if (folder != null)
        {
            Close(folder);
        }
    }
}
