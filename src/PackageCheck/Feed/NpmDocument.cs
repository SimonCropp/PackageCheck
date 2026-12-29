namespace PackageCheck;

/// <summary>
/// What npm says about one version of a package. Apart from its deprecation, none of it changes once the
/// version is published.
/// </summary>
record NpmManifest(string Id, string Version)
{
    public string? License { get; init; }

    public string? Repository { get; init; }

    /// <summary>
    /// The commit that was checked out where the version was published from.
    /// </summary>
    public string? Commit { get; init; }

    /// <summary>
    /// The accounts that could publish the package when this version was.
    /// </summary>
    public IReadOnlyList<string> Owners { get; init; } = [];

    public string? TrustedPublisher { get; init; }

    /// <summary>
    /// The account that published the version. Null when a trusted publisher did.
    /// </summary>
    public string? Publisher { get; init; }

    public bool HasProvenance { get; init; }

    public NpmDependencies Dependencies { get; init; } = NpmDependencies.None;

    public IReadOnlyDictionary<string, string> Scripts { get; init; } = new Dictionary<string, string>();

    public string? Tarball { get; init; }

    /// <summary>
    /// Hashes of the package file, each as "algorithm-base64".
    /// </summary>
    public IReadOnlyList<string> Integrity { get; init; } = [];
}

/// <summary>
/// Everything npm says about a package, in one answer: each version, who owned it then, and what has
/// been deprecated.
/// </summary>
record NpmDocument(string Id)
{
    // What npm puts in the place of a package it takes down
    const string holder = "https://github.com/npm/security-holder";

    static readonly string[] installScripts = ["preinstall", "install", "postinstall"];

    /// <summary>
    /// The accounts that can publish the package today.
    /// </summary>
    public IReadOnlyList<string> Owners { get; init; } = [];

    public IReadOnlyList<VersionInfo> Versions { get; init; } = [];

    /// <summary>
    /// By version, as <see cref="SemanticVersion.ToNormalizedString"/> spells it.
    /// </summary>
    public IReadOnlyDictionary<string, NpmManifest> Manifests { get; init; } = new Dictionary<string, NpmManifest>();

    /// <summary>
    /// Reads the answer. The versions of a package that npm has taken down are gone, and what npm put in
    /// their place is not a version of it.
    /// </summary>
    public static NpmDocument Read(JsonElement root, string id)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("npm answered with something that is not a package.");
        }

        var name = Json.Text(root, "name") ?? id;
        var latest = Json.Object(root, "dist-tags") is { } tags ? Json.Text(tags, "latest") : null;
        var times = Json.Object(root, "time");
        var versions = new List<(NuGetVersion Version, VersionInfo Info)>();
        var manifests = new Dictionary<string, NpmManifest>(StringComparer.OrdinalIgnoreCase);
        if (Json.Object(root, "versions") is { } listed)
        {
            foreach (var item in listed.EnumerateObject())
            {
                if (item.Value.ValueKind != JsonValueKind.Object ||
                    !NuGetVersion.TryParse(item.Name, out var version))
                {
                    continue;
                }

                var normalized = version.ToNormalizedString();
                var manifest = ReadManifest(item.Value, name, normalized);
                if (string.Equals(manifest.Repository, holder, StringComparison.OrdinalIgnoreCase) ||
                    !manifests.TryAdd(normalized, manifest))
                {
                    continue;
                }

                var published = times is { } dates &&
                                Json.Text(dates, item.Name) is { } date &&
                                DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                    ? parsed
                    : (DateTimeOffset?) null;
                versions.Add(
                    (
                        version,
                        new(normalized, published, true)
                        {
                            Deprecation = PlainText.OneLine(Json.Text(item.Value, "deprecated")),
                            IsLatest = item.Name == latest
                        }));
            }
        }

        return new(name)
        {
            Owners = Accounts(root),
            Manifests = manifests,
            Versions = versions
                .OrderBy(_ => _.Version)
                .Select(_ => _.Info)
                .ToList()
        };
    }

    static NpmManifest ReadManifest(JsonElement root, string id, string version)
    {
        var dist = Json.Object(root, "dist");
        var integrity = new List<string>();
        if (dist is { } file)
        {
            integrity.AddRange((Json.Text(file, "integrity") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
            // The oldest versions have only this. It comes last, since the first that can be checked is.
            if (Json.Text(file, "shasum") is {Length: 40} hash && hash.All(char.IsAsciiHexDigit))
            {
                integrity.Add($"sha1-{Convert.ToBase64String(Convert.FromHexString(hash))}");
            }
        }

        return new(id, version)
        {
            License = ReadLicense(root),
            Repository = ReadRepository(root),
            Commit = ReadCommit(root),
            Owners = Accounts(root),
            TrustedPublisher = ReadTrustedPublisher(root),
            Publisher = ReadPublisher(root),
            HasProvenance = dist is { } published &&
                            Json.Object(published, "attestations") is { } attestations &&
                            Json.Object(attestations, "provenance") != null,
            Dependencies = NpmDependencies.Read(root),
            Scripts = ReadInstallScripts(root),
            Tarball = dist is { } source ? Json.Text(source, "tarball") : null,
            Integrity = integrity
        };
    }

    // Who published is written as "GitHub Actions" for every package that a workflow publishes. What says
    // that npm had been told to expect that workflow is the entry for the trusted publisher.
    static string? ReadTrustedPublisher(JsonElement root)
    {
        if (Json.Object(root, "_npmUser") is not { } user ||
            Json.Object(user, "trustedPublisher") is not { } publisher)
        {
            return null;
        }

        return Json.Text(publisher, "id") switch
        {
            "github" => "GitHub Actions",
            "gitlab" => "GitLab CI/CD",
            "circleci" => "CircleCI",
            { } other => PlainText.OneLine(other) ?? "not named",
            null => "not named"
        };
    }

    static string? ReadPublisher(JsonElement root)
    {
        if (Json.Object(root, "_npmUser") is not { } user ||
            Json.Object(user, "trustedPublisher") != null)
        {
            return null;
        }

        return Json.Text(user, "name");
    }

    static string? ReadCommit(JsonElement root)
    {
        if (Json.Text(root, "gitHead")?.Trim() is {Length: >= 7 and <= 64} commit && commit.All(char.IsAsciiHexDigit))
        {
            return commit;
        }

        return null;
    }

    static List<string> Accounts(JsonElement root)
    {
        var names = new List<string>();
        if (root.TryGetProperty("maintainers", out var listed) && listed.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in listed.EnumerateArray())
            {
                var name = item.ValueKind == JsonValueKind.Object
                    ? Json.Text(item, "name")
                    // The oldest documents hold "name <address>"
                    : item.ValueKind == JsonValueKind.String
                        ? item.GetString()?.Split('<')[0]
                        : null;
                if (PlainText.OneLine(name) is { } account)
                {
                    names.Add(account);
                }
            }
        }

        return names
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyDictionary<string, string> ReadInstallScripts(JsonElement root)
    {
        var scripts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Json.Object(root, "scripts") is { } listed)
        {
            foreach (var name in installScripts)
            {
                if (Json.Text(listed, name) is { } command && !string.IsNullOrWhiteSpace(command))
                {
                    scripts[name] = command;
                }
            }
        }

        return scripts;
    }

    static string? ReadLicense(JsonElement root)
    {
        if (root.TryGetProperty("license", out var license) && LicenseName(license) is { } name)
        {
            return name;
        }

        // How a package with a choice of licenses said so before there were expressions
        if (root.TryGetProperty("licenses", out var licenses))
        {
            if (licenses.ValueKind == JsonValueKind.Array)
            {
                return PlainText.OneLine(string.Join(" OR ", licenses.EnumerateArray().Select(LicenseName).Where(_ => _ != null)));
            }

            return LicenseName(licenses);
        }

        return null;
    }

    static string? LicenseName(JsonElement license)
    {
        if (license.ValueKind == JsonValueKind.String)
        {
            return PlainText.OneLine(license.GetString());
        }

        if (license.ValueKind == JsonValueKind.Object)
        {
            return PlainText.OneLine(Json.Text(license, "type") ?? Json.Text(license, "name"));
        }

        return null;
    }

    static string? ReadRepository(JsonElement root)
    {
        if (!root.TryGetProperty("repository", out var repository))
        {
            return null;
        }

        var url = repository.ValueKind switch
        {
            JsonValueKind.String => repository.GetString(),
            JsonValueKind.Object => Json.Text(repository, "url"),
            _ => null
        };
        return PlainText.OneLine(RepositoryUrl.Normalize(NpmSpec.ExpandHost(url)));
    }
}
