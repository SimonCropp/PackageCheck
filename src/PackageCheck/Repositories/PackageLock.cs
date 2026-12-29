namespace PackageCheck;

/// <summary>
/// package-lock.json, and npm-shrinkwrap.json, which is the same file under a name that gets published.
/// </summary>
/// <remarks>
/// Since npm 7 it lists every folder a package is put in, and what a project gets is found the way Node
/// finds it: the nearest node_modules going up. Before that it was a tree with the names as keys.
/// </remarks>
sealed class PackageLock : NpmLock
{
    const string modules = "node_modules/";

    static readonly JsonDocumentOptions options = new()
    {
        AllowTrailingCommas = true
    };

    readonly Dictionary<string, LockedPackage> folders = new(StringComparer.Ordinal);
    readonly HashSet<string> projects = new(StringComparer.Ordinal);

    public static NpmLock? Read(string text)
    {
        using var document = JsonDocument.Parse(text, options);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var result = new PackageLock();
        if (Json.Object(root, "packages") is { } packages)
        {
            foreach (var item in packages.EnumerateObject())
            {
                result.Add(item.Name, item.Value);
            }
        }
        else
        {
            result.projects.Add("");
            result.AddTree(root, "");
        }

        return result;
    }

    void Add(string folder, JsonElement value)
    {
        var start = folder.LastIndexOf(modules, StringComparison.Ordinal);
        if (start < 0)
        {
            // A project of the repository
            projects.Add(folder);
            return;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        // Named only when that is not what the folder is called
        var id = Json.Text(value, "name") ?? folder[(start + modules.Length)..];
        if (IsTrue(value, "link"))
        {
            folders[folder] = new(id, "0.0.0")
            {
                Local = true
            };
            return;
        }

        // Comes inside the file of another package, and is read as part of that one. What the repository
        // itself bundles when it is published is marked the same, and is fetched like anything else.
        if (IsTrue(value, "inBundle") &&
            Json.Text(value, "resolved") == null &&
            folder[..start].Contains(modules, StringComparison.Ordinal))
        {
            return;
        }

        folders[folder] = LockedPackage.From(id, LockedPackage.Exact(Json.Text(value, "version")), Json.Text(value, "resolved"), Json.Text(value, "integrity"));
    }

    void AddTree(JsonElement parent, string folder)
    {
        if (Json.Object(parent, "dependencies") is not { } dependencies)
        {
            return;
        }

        foreach (var item in dependencies.EnumerateObject())
        {
            if (item.Value.ValueKind != JsonValueKind.Object || IsTrue(item.Value, "bundled"))
            {
                continue;
            }

            var path = $"{folder}{modules}{item.Name}";
            // The version of anything not from a registry is its address
            var spec = NpmSpec.Parse(item.Name, Json.Text(item.Value, "version") ?? "");
            folders[path] = spec.Kind == NpmSpecKind.Exact
                ? LockedPackage.From(spec.Id, spec.Value, Json.Text(item.Value, "resolved"), Json.Text(item.Value, "integrity"))
                : LockedPackage.From(spec.Id, null, Json.Text(item.Value, "version"), null);
            AddTree(item.Value, $"{path}/");
        }
    }

    static bool IsTrue(JsonElement value, string name) =>
        value.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.True;

    public override IEnumerable<LockedPackage> Packages => folders.Values;

    public override bool Covers(string project, IReadOnlyList<NpmRequest> requests) =>
        projects.Contains(project);

    public override LockedPackage? Find(string project, NpmRequest request)
    {
        for (var folder = project;; folder = folder[..Math.Max(0, folder.LastIndexOf('/'))])
        {
            var path = folder.Length == 0 ? $"{modules}{request.Name}" : $"{folder}/{modules}{request.Name}";
            if (folders.TryGetValue(path, out var found))
            {
                return found;
            }

            if (folder.Length == 0)
            {
                return null;
            }
        }
    }
}
