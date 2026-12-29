namespace PackageCheck;

/// <summary>
/// bun.lock, the text form that bun has written since 1.2.
/// </summary>
/// <remarks>
/// Each package is an array that starts with its name and version. A second version of a package is filed
/// under whatever needs it: "parent/name".
/// </remarks>
sealed class BunLock : NpmLock
{
    static readonly JsonDocumentOptions options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    readonly Dictionary<string, LockedPackage> packages = new(StringComparer.Ordinal);
    readonly Dictionary<string, string?> projects = new(StringComparer.Ordinal);

    public static NpmLock? Read(string text)
    {
        using var document = JsonDocument.Parse(text, options);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Json.Object(root, "workspaces") is not { } workspaces)
        {
            return null;
        }

        var result = new BunLock();
        foreach (var item in workspaces.EnumerateObject())
        {
            result.projects[item.Name] = item.Value.ValueKind == JsonValueKind.Object ? Json.Text(item.Value, "name") : null;
        }

        if (Json.Object(root, "packages") is { } listed)
        {
            foreach (var item in listed.EnumerateObject())
            {
                if (ReadPackage(item.Value) is { } package)
                {
                    result.packages[item.Name] = package;
                }
            }
        }

        return result;
    }

    static LockedPackage? ReadPackage(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parts = value.EnumerateArray().ToList();
        if (parts.Count == 0 || parts[0].ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = parts[0].GetString()!;
        // The first character of a scoped name is an @ as well
        var separator = text.IndexOf('@', Math.Min(1, text.Length));
        if (separator < 0)
        {
            return null;
        }

        var id = text[..separator];
        var reference = text[(separator + 1)..];
        if (LockedPackage.Exact(reference) is not { } version)
        {
            return LockedPackage.From(id, null, reference, null);
        }

        var registry = parts.Count > 1 && parts[1].ValueKind == JsonValueKind.String ? parts[1].GetString() : null;
        var hash = parts[^1].ValueKind == JsonValueKind.String ? parts[^1].GetString() : null;
        return LockedPackage.From(id, version, registry, hash);
    }

    public override IEnumerable<LockedPackage> Packages => packages.Values;

    public override bool Covers(string project, IReadOnlyList<NpmRequest> requests) =>
        projects.ContainsKey(project);

    public override LockedPackage? Find(string project, NpmRequest request)
    {
        if (projects.GetValueOrDefault(project) is { } name &&
            packages.TryGetValue($"{name}/{request.Name}", out var own))
        {
            return own;
        }

        return packages.GetValueOrDefault(request.Name);
    }
}
