namespace PackageCheck;

/// <summary>
/// One page of what a registry's search answers.
/// </summary>
/// <param name="Total">How many packages match, on every page together.</param>
/// <param name="Packages">The packages on this page.</param>
record SearchResults(int Total, IReadOnlyList<PackageListing> Packages)
{
    // nuget.org's search gives at most 1000 packages at a time, and nothing past the 4000th. The first page is
    // small because an account's best known packages come first, and those are most often the ones it
    // shares.
    static readonly (int Skip, int Take)[] nuGetPages = [(0, 100), (100, 900), (1000, 1000), (2000, 1000), (3000, 1000)];

    /// <summary>
    /// Whether any package an account owns, bar one, is also owned by one of the others. Null when the
    /// search stops listing the account's packages before the end and none of those listed is shared.
    /// </summary>
    /// <param name="page">Asks for the account's packages, some to skip and some to take.</param>
    /// <param name="others">The accounts it may own something with.</param>
    /// <param name="except">The package that is not counted.</param>
    /// <param name="pages">The pages the search will give. Null for those of nuget.org's.</param>
    public static async Task<bool?> OwnsWith(
        Func<int, int, Task<SearchResults>> page,
        IReadOnlyList<string> others,
        string except,
        IEnumerable<(int Skip, int Take)>? pages = null)
    {
        foreach (var (skip, take) in pages ?? nuGetPages)
        {
            var results = await page(skip, take);
            var shared = results
                .Packages
                .Where(_ => !string.Equals(_.Id, except, StringComparison.OrdinalIgnoreCase))
                .Any(_ => _.Owners.Intersect(others, StringComparer.OrdinalIgnoreCase).Any());
            if (shared)
            {
                return true;
            }

            if (skip + results.Packages.Count >= results.Total)
            {
                return false;
            }

            // Fewer than it said there were, so what is left cannot be had
            if (results.Packages.Count < take)
            {
                return null;
            }
        }

        return null;
    }

    public static SearchResults Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("nuget.org's search answered with something that is not a list of packages.");
        }

        var total = root.TryGetProperty("totalHits", out var hits) && hits.TryGetInt32(out var count) ? count : 0;
        var packages = new List<PackageListing>();
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.String ||
                id.GetString() is not { Length: > 0 } name)
            {
                continue;
            }

            var reserved = item.TryGetProperty("verified", out var verified) && verified.ValueKind == JsonValueKind.True;
            packages.Add(new(name, Owners(item), reserved));
        }

        return new(total, packages);
    }

    public static SearchResults ReadNpm(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("objects", out var data) ||
            data.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("npm's search answered with something that is not a list of packages.");
        }

        var total = root.TryGetProperty("total", out var hits) && hits.TryGetInt32(out var count) ? count : 0;
        var packages = new List<PackageListing>();
        foreach (var item in data.EnumerateArray())
        {
            if (Json.Object(item, "package") is not { } package ||
                Json.Text(package, "name") is not {Length: > 0} name)
            {
                continue;
            }

            var owners = package.TryGetProperty("maintainers", out var maintainers) && maintainers.ValueKind == JsonValueKind.Array
                ? maintainers
                    .EnumerateArray()
                    .Select(_ => Json.Text(_, "username"))
                    .OfType<string>()
                    .ToList()
                : [];
            packages.Add(new(name, owners, false));
        }

        return new(total, packages);
    }

    // A package with one owner is sometimes given that owner as a string, and not as a list of one
    static IReadOnlyList<string> Owners(JsonElement item)
    {
        if (!item.TryGetProperty("owners", out var owners))
        {
            return [];
        }

        if (owners.ValueKind == JsonValueKind.String)
        {
            return owners.GetString() is { Length: > 0 } single ? [single] : [];
        }

        if (owners.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return owners
            .EnumerateArray()
            .Where(_ => _.ValueKind == JsonValueKind.String)
            .Select(_ => _.GetString()!)
            .Where(_ => _.Length > 0)
            .ToList();
    }
}
