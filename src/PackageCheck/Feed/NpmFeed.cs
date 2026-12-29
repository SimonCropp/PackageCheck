namespace PackageCheck;

/// <summary>
/// registry.npmjs.org. Everything it says about a package comes in one answer, and only the versions being
/// compared are downloaded.
/// </summary>
public sealed class NpmFeed :
    IPackageFeed,
    IOwnerSearch,
    IDisposable
{
    const string registry = "https://registry.npmjs.org";

    // What the search gives at a time, and how far into its results it goes. Asked for anything past
    // that, it starts again from the beginning.
    const int pageSize = 250;
    const int searchLimit = 5000;

    readonly CachedHttp http;
    readonly CachedHttp search;
    readonly ConcurrentDictionary<string, Lazy<Task<NpmDocument?>>> documents = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<VersionInfo>>>> versions = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, Lazy<Task<SearchResults>>> searches = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="cacheDirectory">
    /// Where to keep what npm says about each package, and what its search says about who owns what. npm is
    /// asked every few minutes whether the first has changed, and the second is used for an hour. Package
    /// files are kept nowhere.
    /// </param>
    public NpmFeed(string? cacheDirectory = null) :
        this(
            new SocketsHttpHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All
            },
            cacheDirectory)
    {
    }

    internal NpmFeed(HttpMessageHandler handler, string? cacheDirectory)
    {
        http = new(handler, cacheDirectory, "npm");
        search = new(handler, cacheDirectory, "npm-search", 2000, TimeSpan.FromHours(1));
    }

    public Ecosystem Ecosystem => Ecosystem.Npm;

    public Task<IReadOnlyList<VersionInfo>> GetVersions(string id, Cancel cancel = default) =>
        versions.GetOrAdd(id, _ => new(() => LoadVersions(_, cancel))).Value;

    async Task<IReadOnlyList<VersionInfo>> LoadVersions(string id, Cancel cancel)
    {
        var document = await GetDocument(id, cancel);
        if (document == null || document.Versions.Count == 0)
        {
            return [];
        }

        var advisories = await LoadAdvisories(document, cancel);
        if (advisories.Count == 0)
        {
            return document.Versions;
        }

        return document
            .Versions
            .Select(_ =>
                _ with
                {
                    Advisories = Affecting(NuGetVersion.Parse(_.Version))
                })
            .ToList();

        List<Advisory> Affecting(NuGetVersion version) =>
            advisories
                .Where(_ => _.Affected.Covers(version))
                .Select(_ => _.Advisory)
                .ToList();
    }

    // The endpoint "npm audit" uses. It answers with the advisories that affect any of the versions given.
    async Task<IReadOnlyList<NpmAdvisory>> LoadAdvisories(NpmDocument document, Cancel cancel)
    {
        var asked = new Dictionary<string, IEnumerable<string>>
        {
            [document.Id] = document.Versions.Select(_ => _.Version)
        };
        using var content = new StringContent(JsonSerializer.Serialize(asked), Encoding.UTF8, "application/json");
        using var response = await http.Direct.PostAsync($"{registry}/-/npm/v1/security/advisories/bulk", content, cancel);
        response.EnsureSuccessStatusCode();
        using var answer = await ReadJson(response, cancel);
        return NpmAdvisory.Read(answer.RootElement, document.Id);
    }

    static async Task<JsonDocument> ReadJson(HttpResponseMessage response, Cancel cancel)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
    }

    Task<NpmDocument?> GetDocument(string id, Cancel cancel) =>
        documents.GetOrAdd(id, _ => new(() => LoadDocument(_, cancel))).Value;

    async Task<NpmDocument?> LoadDocument(string id, Cancel cancel)
    {
        // Nothing on npm has a name like this, and it would ask for some other address
        if (!NpmName.IsValid(id))
        {
            return null;
        }

        using var response = await http.Cached.GetAsync($"{registry}/{NpmName.Escape(id)}", cancel);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        using var answer = await ReadJson(response, cancel);
        return NpmDocument.Read(answer.RootElement, id);
    }

    async Task<NpmManifest?> GetManifest(string id, string version, Cancel cancel)
    {
        var document = await GetDocument(id, cancel);
        return document?.Manifests.GetValueOrDefault(NuGetVersion.Parse(version).ToNormalizedString());
    }

    public async Task<string?> GetRepository(string id, string version, Cancel cancel = default)
    {
        var manifest = await GetManifest(id, version, cancel);
        return manifest?.Repository;
    }

    public async Task<PackageOwners?> GetOwners(string id, Cancel cancel = default)
    {
        var document = await GetDocument(id, cancel);
        if (document == null || document.Versions.Count == 0)
        {
            return null;
        }

        return new(document.Id, document.Owners);
    }

    public async Task<long?> GetPackageSize(string id, string version, Cancel cancel = default)
    {
        if (await GetManifest(id, version, cancel) is not { } manifest)
        {
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Head, FileAddress(manifest));
        using var response = await http.Direct.SendAsync(request, cancel);
        if (response.IsSuccessStatusCode)
        {
            return response.Content.Headers.ContentLength;
        }

        return null;
    }

    // What npm says is where the file is, as long as that is npm
    static Uri FileAddress(NpmManifest manifest)
    {
        if (Uri.TryCreate(manifest.Tarball, UriKind.Absolute, out var address) &&
            address.Host == new Uri(registry).Host)
        {
            return new UriBuilder(address)
            {
                Scheme = Uri.UriSchemeHttps,
                Port = -1
            }.Uri;
        }

        throw new InvalidDataException($"npm does not say where the file of {manifest.Id} {manifest.Version} is.");
    }

    public async Task<Stream?> OpenPackage(string id, string version, Cancel cancel = default)
    {
        if (await GetManifest(id, version, cancel) is not { } manifest)
        {
            return null;
        }

        using var response = await http.Direct.GetAsync(FileAddress(manifest), HttpCompletionOption.ResponseHeadersRead, cancel);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var stream = TempFile.Create();
        try
        {
            await response.Content.CopyToAsync(stream, cancel);
            stream.Position = 0;
            await EnsureIntact(manifest, stream, cancel);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }

        stream.Position = 0;
        return stream;
    }

    public async Task<bool> HasFile(string id, string version, string hash, Cancel cancel = default)
    {
        var manifest = await GetManifest(id, version, cancel);
        return manifest != null &&
               manifest.Integrity.Intersect(hash.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal).Any();
    }

    // npm says what the file hashes to, and every client that installs it checks
    static async Task EnsureIntact(NpmManifest manifest, Stream stream, Cancel cancel)
    {
        foreach (var expected in manifest.Integrity)
        {
            var separator = expected.IndexOf('-');
            var algorithm = separator < 0 ? expected : expected[..separator];
            stream.Position = 0;
            var hash = algorithm switch
            {
                "sha512" => await System.Security.Cryptography.SHA512.HashDataAsync(stream, cancel),
                "sha384" => await System.Security.Cryptography.SHA384.HashDataAsync(stream, cancel),
                "sha256" => await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancel),
                "sha1" => await System.Security.Cryptography.SHA1.HashDataAsync(stream, cancel),
                _ => null
            };
            if (hash == null)
            {
                continue;
            }

            if (Convert.ToBase64String(hash) != expected[(separator + 1)..])
            {
                throw new InvalidDataException($"The file npm gave for {manifest.Id} {manifest.Version} is not the one it says it has.");
            }

            return;
        }
    }

    public Task<Stream?> OpenSymbols(string id, string version, Cancel cancel = default) =>
        Task.FromResult<Stream?>(null);

    public async Task<PackageFacts?> ReadFacts(string id, string version, Cancel cancel = default)
    {
        if (await GetManifest(id, version, cancel) is not { } manifest)
        {
            return null;
        }

        await using var package = await OpenPackage(id, version, cancel);
        if (package == null)
        {
            return null;
        }

        var provenance = manifest.HasProvenance ? await LoadProvenance(manifest, package, cancel) : null;
        package.Position = 0;
        return await NpmInspector.Inspect(package, manifest, provenance, cancel);
    }

    async Task<NpmProvenance?> LoadProvenance(NpmManifest manifest, Stream package, Cancel cancel)
    {
        package.Position = 0;
        var hash = await System.Security.Cryptography.SHA512.HashDataAsync(package, cancel);
        using var response = await http.Direct.GetAsync($"{registry}/-/npm/v1/attestations/{NpmName.Escape(manifest.Id)}@{Uri.EscapeDataString(manifest.Version)}", cancel);
        // The version is listed as having it. For a few, this is what npm answers all the same.
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        using var answer = await ReadJson(response, cancel);
        return NpmAttestation.Read(answer.RootElement, Convert.ToHexStringLower(hash));
    }

    /// <summary>
    /// Always null: npm reserves no names outside scopes, and only a scope's owner can publish into it.
    /// </summary>
    public Task<PackageListing?> FindListing(string id, Cancel cancel = default) =>
        Task.FromResult<PackageListing?>(null);

    public Task<bool?> OwnsWith(string owner, IReadOnlyList<string> others, string except, Cancel cancel = default) =>
        SearchResults.OwnsWith(
            (skip, take) => Search(owner, skip, take, cancel),
            others,
            except,
            Pages(searchLimit));

    static IEnumerable<(int Skip, int Take)> Pages(int limit)
    {
        for (var skip = 0; skip < limit; skip += pageSize)
        {
            yield return (skip, pageSize);
        }
    }

    /// <summary>
    /// The packages an account maintains today, the best known first, and no more of them than asked for.
    /// </summary>
    internal async Task<IReadOnlyList<string>> GetOwned(string owner, int limit, Cancel cancel)
    {
        var owned = new List<string>();
        foreach (var (skip, take) in Pages(limit))
        {
            var results = await Search(owner, skip, take, cancel);
            owned.AddRange(
                results
                    .Packages
                    .Where(_ => _.Owners.Contains(owner, StringComparer.OrdinalIgnoreCase))
                    .Select(_ => _.Id));
            if (results.Packages.Count < take || skip + take >= results.Total)
            {
                break;
            }
        }

        return owned;
    }

    // Asked once in a run, however many packages want the same answer. A failure is kept as well:
    // asking again for every package would only fail as many times.
    Task<SearchResults> Search(string owner, int skip, int take, Cancel cancel) =>
        searches.GetOrAdd($"{owner}|{skip}|{take}", _ => new(() => LoadSearch(owner, skip, take, cancel))).Value;

    async Task<SearchResults> LoadSearch(string owner, int skip, int take, Cancel cancel)
    {
        try
        {
            using var response = await search.Cached.GetAsync($"{registry}/-/v1/search?text={Uri.EscapeDataString($"maintainer:{owner}")}&size={take}&from={skip}", cancel);
            response.EnsureSuccessStatusCode();
            using var answer = await ReadJson(response, cancel);
            return SearchResults.ReadNpm(answer.RootElement);
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or JsonException or InvalidDataException ||
            (exception is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            // Carrying on without the answer would change what is said about a package for no reason
            // the package gave
            throw new HttpRequestException($"npm's search could not be asked who owns what ({exception.Message}). Run again later, or pass --no-owner-search and --no-malware-owners.", exception);
        }
    }

    public void Dispose()
    {
        http.Dispose();
        search.Dispose();
    }
}
