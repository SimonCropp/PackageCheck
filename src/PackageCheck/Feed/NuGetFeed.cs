namespace PackageCheck;

/// <summary>
/// nuget.org. Packages already restored on this machine are read from the global packages folder, so
/// only the versions being compared against have to be downloaded.
/// </summary>
public sealed class NuGetFeed :
    IPackageFeed,
    IOwnerSearch,
    IDisposable
{
    const string symbolsUrl = "https://globalcdn.nuget.org/symbol-packages/";

    readonly SourceRepository repository;
    readonly SourceCacheContext cache = new();

    // NuGet otherwise keeps a copy of each package it downloads in its own cache folder. With this,
    // what is downloaded goes to the stream it was asked for and nowhere else.
    readonly SourceCacheContext packages = new()
    {
        DirectDownload = true
    };

    readonly CachedHttp http;
    readonly CachedHttp search;
    readonly string globalPackages;
    readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<VersionInfo>>>> versions = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, Lazy<Task<SearchResults>>> searches = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="source">The feed's service index.</param>
    /// <param name="cacheDirectory">
    /// Where to keep the nuspec of a version that is not restored on this machine, and what the search
    /// says about who owns what. A version's nuspec does not change, so it is asked for once. What the
    /// search says is used for an hour. Package files are kept nowhere.
    /// </param>
    public NuGetFeed(string source = "https://api.nuget.org/v3/index.json", string? cacheDirectory = null)
    {
        repository = Repository.Factory.GetCoreV3(source);
        globalPackages = SettingsUtility.GetGlobalPackagesFolder(Settings.LoadDefaultSettings(null));
        // The feed says a nuspec is good for two minutes, but a published version is never changed
        http = new(new SocketsHttpHandler(), cacheDirectory, "nuspec", 5000, TimeSpan.FromDays(30));
        // The search does not say how long its answers are good for. The same hour that what GitHub
        // says about a repository is used for.
        search = new(new SocketsHttpHandler(), cacheDirectory, "search", 2000, TimeSpan.FromHours(1));
    }

    public Task<IReadOnlyList<VersionInfo>> GetVersions(string id, Cancel cancel = default) =>
        versions.GetOrAdd(id, _ => new(() => LoadVersions(_, cancel))).Value;

    async Task<IReadOnlyList<VersionInfo>> LoadVersions(string id, Cancel cancel)
    {
        var resource = await Resource<PackageMetadataResource>(cancel);
        var items = await resource.GetMetadataAsync(id, true, true, cache, NullLogger.Instance, cancel);
        var result = new List<(NuGetVersion Version, VersionInfo Info)>();
        foreach (var item in items)
        {
            var version = item.Identity.Version;
            var deprecation = await item.GetDeprecationMetadataAsync();
            // nuget.org reports an unlisted version as published in 1900
            var published = item.Published is { Year: > 1900 } date ? date : (DateTimeOffset?) null;
            var info = new VersionInfo(version.ToNormalizedString(), published, item.IsListed)
            {
                Deprecation = Describe(deprecation),
                Advisories = item.Vulnerabilities == null
                    ? []
                    : item.Vulnerabilities
                        .Select(_ => new Advisory(_.AdvisoryUrl.ToString(), Severity(_.Severity)))
                        .ToList()
            };
            result.Add((version, info));
        }

        return result
            .OrderBy(_ => _.Version)
            .Select(_ => _.Info)
            .ToList();
    }

    async Task<T> Resource<T>(Cancel cancel)
        where T : class, INuGetResource =>
        await repository.GetResourceAsync<T>(cancel) ??
        throw new InvalidOperationException($"The feed {repository.PackageSource.Source} does not offer {typeof(T).Name}.");

    static string? Describe(PackageDeprecationMetadata? deprecation)
    {
        if (deprecation == null)
        {
            return null;
        }

        var reasons = deprecation.Reasons == null ? "" : string.Join(", ", deprecation.Reasons.Order(StringComparer.Ordinal));
        if (reasons.Length == 0)
        {
            reasons = "no reason given";
        }

        var alternate = deprecation.AlternatePackage?.PackageId;
        return alternate == null ? reasons : $"{reasons}; use {alternate} instead";
    }

    static ExposureLevel Severity(int severity) =>
        severity switch
        {
            0 => ExposureLevel.Low,
            1 => ExposureLevel.Moderate,
            2 => ExposureLevel.High,
            3 => ExposureLevel.Critical,
            _ => ExposureLevel.Unknown
        };

    string RestoredPath(string id, NuGetVersion version)
    {
        var lowerId = id.ToLowerInvariant();
        var lowerVersion = version.ToNormalizedString().ToLowerInvariant();
        return Path.Combine(globalPackages, lowerId, lowerVersion, $"{lowerId}.{lowerVersion}.nupkg");
    }

    // Where the feed keeps each version's files by name: the nupkg and, beside it, the nuspec alone
    async Task<string?> ContainerUrl(string id, NuGetVersion version, string file, Cancel cancel)
    {
        var index = await Resource<ServiceIndexResourceV3>(cancel);
        var container = index.GetServiceEntryUri(ServiceTypes.PackageBaseAddress);
        if (container == null)
        {
            return null;
        }

        var lowerId = id.ToLowerInvariant();
        var lowerVersion = version.ToNormalizedString().ToLowerInvariant();
        return $"{container.AbsoluteUri.TrimEnd('/')}/{lowerId}/{lowerVersion}/{file}";
    }

    public async Task<long?> GetPackageSize(string id, string version, Cancel cancel = default)
    {
        var parsed = NuGetVersion.Parse(version);
        var restored = RestoredPath(id, parsed);
        if (File.Exists(restored))
        {
            return new FileInfo(restored).Length;
        }

        var lowerId = id.ToLowerInvariant();
        var url = await ContainerUrl(id, parsed, $"{lowerId}.{parsed.ToNormalizedString().ToLowerInvariant()}.nupkg", cancel);
        if (url == null)
        {
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Head, url);
        using var response = await http.Direct.SendAsync(request, cancel);
        return response.IsSuccessStatusCode ? response.Content.Headers.ContentLength : null;
    }

    public async Task<string?> GetRepository(string id, string version, Cancel cancel = default)
    {
        var parsed = NuGetVersion.Parse(version);
        var lowerId = id.ToLowerInvariant();
        var restored = Path.Combine(Path.GetDirectoryName(RestoredPath(id, parsed))!, $"{lowerId}.nuspec");
        if (File.Exists(restored))
        {
            await using var file = File.OpenRead(restored);
            return RepositoryIn(file);
        }

        var url = await ContainerUrl(id, parsed, $"{lowerId}.nuspec", cancel);
        if (url == null)
        {
            return null;
        }

        using var response = await http.Cached.GetAsync(url, cancel);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        return RepositoryIn(stream);
    }

    static string? RepositoryIn(Stream nuspec) =>
        RepositoryUrl.Normalize(new NuspecReader(nuspec).GetRepositoryMetadata()?.Url);

    public async Task<Stream?> OpenPackage(string id, string version, Cancel cancel = default)
    {
        var parsed = NuGetVersion.Parse(version);
        var restored = RestoredPath(id, parsed);
        if (File.Exists(restored))
        {
            return new FileStream(restored, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }

        var resource = await Resource<FindPackageByIdResource>(cancel);
        var stream = TempStream();
        try
        {
            if (!await resource.CopyNupkgToStreamAsync(id, parsed, stream, packages, NullLogger.Instance, cancel))
            {
                await stream.DisposeAsync();
                return null;
            }
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }

        stream.Position = 0;
        return stream;
    }

    public async Task<Stream?> OpenSymbols(string id, string version, Cancel cancel = default)
    {
        var lowerVersion = NuGetVersion.Parse(version).ToNormalizedString().ToLowerInvariant();
        var url = $"{symbolsUrl}{id.ToLowerInvariant()}.{lowerVersion}.snupkg";
        using var response = await http.Direct.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var stream = TempStream();
        try
        {
            await response.Content.CopyToAsync(stream, cancel);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }

        stream.Position = 0;
        return stream;
    }

    public async Task<PackageOwners?> GetOwners(string id, Cancel cancel = default)
    {
        var index = await Resource<ServiceIndexResourceV3>(cancel);
        var container = index.GetServiceEntryUri(ServiceTypes.PackageBaseAddress);
        if (container == null)
        {
            return new(id, []);
        }

        // The feed is asked first whether the package is there at all. It answers from a CDN, and most of
        // what is asked about here was deleted long ago.
        var listing = $"{container.AbsoluteUri.TrimEnd('/')}/{Uri.EscapeDataString(id.ToLowerInvariant())}/index.json";
        NuGetVersion? latest;
        using (var response = await http.Direct.GetAsync(listing, cancel))
        {
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancel);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
            latest = document.RootElement.TryGetProperty("versions", out var listed) && listed.ValueKind == JsonValueKind.Array
                ? listed
                    .EnumerateArray()
                    .Select(_ => NuGetVersion.TryParse(_.GetString(), out var version) ? version : null)
                    .LastOrDefault(_ => _ != null)
                : null;
        }

        if (latest == null)
        {
            return null;
        }

        // No API of the feed says who owns a package whose versions are all unlisted. Its page does.
        var details = await repository.GetResourceAsync<PackageDetailsUriResourceV3>(cancel);
        if (details?.GetUri(id, latest) is not { } page)
        {
            return new(id, []);
        }

        using var shown = await http.Direct.GetAsync(page, cancel);
        if (shown.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        shown.EnsureSuccessStatusCode();
        var html = await shown.Content.ReadAsStringAsync(cancel);
        return new(GalleryPage.Id(html, id), GalleryPage.Owners(html));
    }

    public async Task<PackageListing?> FindListing(string id, Cancel cancel = default)
    {
        var results = await Search($"packageid:{id}", 0, 1, cancel);
        return results.Packages.FirstOrDefault(_ => string.Equals(_.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public Task<bool?> OwnsWith(string owner, IReadOnlyList<string> others, string except, Cancel cancel = default) =>
        SearchResults.OwnsWith((skip, take) => Search($"owner:{owner}", skip, take, cancel), others, except);

    // Asked once in a run, however many packages want the same answer. A failure is kept as well:
    // asking again for every package would only fail as many times.
    Task<SearchResults> Search(string query, int skip, int take, Cancel cancel) =>
        searches.GetOrAdd($"{query}|{skip}|{take}", _ => new(() => LoadSearch(query, skip, take, cancel))).Value;

    async Task<SearchResults> LoadSearch(string query, int skip, int take, Cancel cancel)
    {
        var index = await Resource<ServiceIndexResourceV3>(cancel);
        var service = index.GetServiceEntryUri(ServiceTypes.SearchQueryService) ??
                      throw new InvalidOperationException($"The feed {repository.PackageSource.Source} has no search. Pass --no-owner-search.");
        var url = $"{service.AbsoluteUri.TrimEnd('/')}?q={Uri.EscapeDataString(query)}&skip={skip}&take={take}&prerelease=true&semVerLevel=2.0.0";
        try
        {
            using var response = await search.Cached.GetAsync(url, cancel);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancel);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
            return SearchResults.Read(document.RootElement);
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or JsonException or InvalidDataException ||
            (exception is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            // Carrying on without the answer would change what is said about a package for no reason
            // the package gave
            throw new HttpRequestException($"nuget.org's search could not be asked who owns what ({exception.Message}). Run again later, or pass --no-owner-search.", exception);
        }
    }

    // Downloads are read once and thrown away: what is kept is the facts read from them
    static FileStream TempStream() =>
        new(
            Path.Combine(Path.GetTempPath(), $"packagecheck-{Guid.NewGuid():N}.tmp"),
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            81920,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous);

    public void Dispose()
    {
        cache.Dispose();
        packages.Dispose();
        http.Dispose();
        search.Dispose();
    }
}
