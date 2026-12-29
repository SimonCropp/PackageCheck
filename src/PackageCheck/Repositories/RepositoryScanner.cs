namespace PackageCheck;

public record UsedPackage(string Id, string Version)
{
    public Ecosystem Ecosystem { get; init; }

    /// <summary>
    /// True when nothing in the repository asks for the package by name: it came in as a dependency.
    /// </summary>
    public bool Transitive { get; init; }

    /// <summary>
    /// Where an npm package comes from when that is not npm: a git repository, or another registry.
    /// </summary>
    public string? Source { get; init; }

    /// <summary>
    /// For a package from another registry, what the lock file says its file hashes to. A registry that
    /// only passes on what npm has gives the same file.
    /// </summary>
    public string? Hash { get; init; }
}

/// <param name="Directory">The root of the repository.</param>
/// <param name="Name">The name of that directory.</param>
/// <param name="Packages">Each package version the repository uses, once.</param>
/// <param name="Unresolved">Package ids whose version could not be worked out from the files alone.</param>
public record RepositoryPackages(string Directory, string Name, IReadOnlyList<UsedPackage> Packages, IReadOnlyList<string> Unresolved)
{
    /// <summary>
    /// What could not be worked out about the npm packages, each as a line to print.
    /// </summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>
/// Finds the NuGet and npm packages a repository uses by reading its files. Nothing is built, restored or
/// installed.
/// </summary>
public static partial class RepositoryScanner
{
    static readonly HashSet<string> skippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".vs",
        ".idea",
        "bin",
        "obj",
        "node_modules",
        "bower_components",
        "nugets",
        "artifacts",
        "TestResults"
    };

    // Where NuGet once unpacked everything a solution used, and where a JavaScript repository keeps its own
    // projects. Only the second is looked into, and only for what npm has to do with.
    const string packagesDirectory = "packages";

    static readonly string[] projectExtensions = [".csproj", ".fsproj", ".vbproj", ".proj", ".props", ".targets"];
    static readonly string[] itemNames = ["PackageVersion", "PackageReference", "GlobalPackageReference", "PackageDownload", "DotNetCliToolReference"];

    static readonly JsonDocumentOptions jsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    [System.Text.RegularExpressions.GeneratedRegex(@"\$\((\w+)\)")]
    private static partial System.Text.RegularExpressions.Regex PropertyReference();

    /// <summary>
    /// Each path is a repository, or a directory whose children are repositories. A path that is neither
    /// is scanned as if it were one.
    /// </summary>
    public static IReadOnlyList<string> FindRepositories(IEnumerable<string> paths)
    {
        var found = new List<string>();
        foreach (var path in paths)
        {
            var directory = Path.GetFullPath(path);
            if (!Directory.Exists(directory))
            {
                throw new DirectoryNotFoundException($"Directory not found: {directory}");
            }

            if (IsRepository(directory))
            {
                found.Add(directory);
                continue;
            }

            var children = Directory
                .EnumerateDirectories(directory)
                .Where(IsRepository)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (children.Count == 0)
            {
                found.Add(directory);
            }
            else
            {
                found.AddRange(children);
            }
        }

        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // A worktree or submodule has a .git file rather than a .git directory
    static bool IsRepository(string directory)
    {
        var git = Path.Combine(directory, ".git");
        return Directory.Exists(git) || File.Exists(git);
    }

    /// <param name="directory">The repository to scan.</param>
    /// <param name="transitive">
    /// Also report packages that came in as dependencies: of restored projects, and in npm lock files.
    /// </param>
    public static RepositoryPackages Scan(string directory, bool transitive = false)
    {
        directory = Path.GetFullPath(directory);
        var declared = new List<(string Id, string Version)>();
        var projects = new List<(string Path, XDocument Document)>();

        var npm = new NpmScanner(directory, transitive);
        foreach (var (file, isUnderPackages) in EnumerateFiles(directory))
        {
            npm.Add(file);
            if (isUnderPackages)
            {
                continue;
            }

            var name = Path.GetFileName(file);
            if (name.Equals("global.json", StringComparison.OrdinalIgnoreCase))
            {
                ReadJsonMap(file, "msbuild-sdks", _ => _.GetString(), declared);
            }
            else if (name.Equals("dotnet-tools.json", StringComparison.OrdinalIgnoreCase))
            {
                ReadJsonMap(file, "tools", ToolVersion, declared);
            }
            else if (projectExtensions.Contains(Path.GetExtension(name).ToLowerInvariant()) && TryLoad(file) is { } document)
            {
                projects.Add((file, document));
            }
        }

        // A version is often a property set in another file, so every property is read before any item
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, document) in projects)
        {
            ReadProperties(document, properties);
        }

        foreach (var (_, document) in projects)
        {
            ReadItems(document, declared);
        }

        var packages = new Dictionary<string, UsedPackage>(StringComparer.OrdinalIgnoreCase);
        var unresolved = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, rawVersion) in declared)
        {
            if (ResolveVersion(rawVersion, properties) is { } version)
            {
                packages.TryAdd($"{id}/{version}", new(id, version));
            }
            else
            {
                unresolved.Add(id);
            }
        }

        if (transitive)
        {
            foreach (var projectDirectory in projects.Select(_ => Path.GetDirectoryName(_.Path)!).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                ReadAssets(Path.Combine(projectDirectory, "obj", "project.assets.json"), packages);
            }
        }

        // A package whose version was found somewhere is not unresolved just because another file left it off
        unresolved.ExceptWith(packages.Values.Select(_ => _.Id));
        var fromNpm = npm.Scan();

        return new(
            directory,
            Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            packages
                .Values
                .OrderBy(_ => _.Id, StringComparer.OrdinalIgnoreCase)
                .ThenBy(_ => NuGetVersion.Parse(_.Version))
                .Concat(fromNpm.Packages)
                .ToList(),
            unresolved.ToList())
        {
            Notes = fromNpm.Notes
        };
    }

    static IEnumerable<(string File, bool IsUnderPackages)> EnumerateFiles(string directory)
    {
        var pending = new Stack<(string Directory, bool IsUnderPackages)>();
        pending.Push((directory, false));
        while (pending.TryPop(out var next))
        {
            var (current, isUnderPackages) = next;
            var files = Directory.GetFiles(current);
            // An unpacked NuGet package, which is somebody else's
            if (isUnderPackages && files.Any(_ => _.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return (file, isUnderPackages);
            }

            foreach (var child in Directory.EnumerateDirectories(current))
            {
                var name = Path.GetFileName(child);
                if (skippedDirectories.Contains(name) ||
                    IsClientLibraries(current, name) ||
                    File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                pending.Push((child, isUnderPackages || name.Equals(packagesDirectory, StringComparison.OrdinalIgnoreCase)));
            }
        }
    }

    // wwwroot/lib, where an ASP.NET project keeps copies of libraries. Each can hold the package.json its
    // authors build it with.
    static bool IsClientLibraries(string parent, string name) =>
        name.Equals("lib", StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileName(parent).Equals("wwwroot", StringComparison.OrdinalIgnoreCase);

    static XDocument? TryLoad(string file)
    {
        try
        {
            return XDocument.Load(file);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    static void ReadProperties(XDocument document, Dictionary<string, string> properties)
    {
        foreach (var group in document.Descendants().Where(_ => _.Name.LocalName == "PropertyGroup"))
        {
            foreach (var property in group.Elements().Where(_ => !_.HasElements))
            {
                properties[property.Name.LocalName] = property.Value.Trim();
            }
        }
    }

    static void ReadItems(XDocument document, List<(string Id, string Version)> declared)
    {
        var root = document.Root;
        if (root == null)
        {
            return;
        }

        // <Project Sdk="Name/1.2.3">, where several SDKs are separated by semicolons
        foreach (var sdk in (root.Attribute("Sdk")?.Value ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = sdk.IndexOf('/');
            if (separator > 0)
            {
                declared.Add((sdk[..separator], sdk[(separator + 1)..]));
            }
        }

        foreach (var element in root.Descendants())
        {
            var name = element.Name.LocalName;
            if (name == "Sdk" && element.Attribute("Name") is { } sdkName && element.Attribute("Version") is { } sdkVersion)
            {
                declared.Add((sdkName.Value, sdkVersion.Value));
                continue;
            }

            if (!itemNames.Contains(name))
            {
                continue;
            }

            var id = (element.Attribute("Include") ?? element.Attribute("Update"))?.Value.Trim();
            if (string.IsNullOrEmpty(id) || id.Contains("$(") || id.Contains('@') || id.Contains('*'))
            {
                continue;
            }

            var version = element.Attribute("VersionOverride")?.Value ??
                          element.Attribute("Version")?.Value ??
                          element.Elements().FirstOrDefault(_ => _.Name.LocalName == "Version")?.Value;
            // No version here means central package management supplies it from a PackageVersion item
            if (!string.IsNullOrWhiteSpace(version))
            {
                declared.Add((id, version));
            }
        }
    }

    static string? ResolveVersion(string raw, Dictionary<string, string> properties)
    {
        var value = raw.Trim();
        for (var pass = 0; pass < 5 && value.Contains("$("); pass++)
        {
            value = PropertyReference().Replace(value, _ => properties.GetValueOrDefault(_.Groups[1].Value, _.Value));
        }

        if (value.Length == 0 || value.Contains("$(") || value.Contains('*'))
        {
            return null;
        }

        if (NuGetVersion.TryParse(value, out var version))
        {
            return version.ToNormalizedString();
        }

        // For a range, the lowest version it allows is the one NuGet picks
        if (VersionRange.TryParse(value, out var range) && range.MinVersion != null)
        {
            return range.MinVersion.ToNormalizedString();
        }

        return null;
    }

    static string? ToolVersion(JsonElement tool) =>
        tool.ValueKind == JsonValueKind.Object && tool.TryGetProperty("version", out var version)
            ? version.GetString()
            : null;

    static void ReadJsonMap(string file, string property, Func<JsonElement, string?> version, List<(string Id, string Version)> declared)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file), jsonOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty(property, out var map) ||
                map.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var entry in map.EnumerateObject())
            {
                if (version(entry.Value) is { } value)
                {
                    declared.Add((entry.Name, value));
                }
            }
        }
        catch (JsonException)
        {
            // Not a file this tool can read, so it declares nothing
        }
    }

    static void ReadAssets(string file, Dictionary<string, UsedPackage> packages)
    {
        if (!File.Exists(file))
        {
            return;
        }

        try
        {
            using var stream = File.OpenRead(file);
            using var document = JsonDocument.Parse(stream, jsonOptions);
            if (!document.RootElement.TryGetProperty("libraries", out var libraries) ||
                libraries.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var library in libraries.EnumerateObject())
            {
                var separator = library.Name.IndexOf('/');
                if (separator <= 0 ||
                    !library.Value.TryGetProperty("type", out var type) ||
                    type.GetString() != "package" ||
                    !NuGetVersion.TryParse(library.Name[(separator + 1)..], out var version))
                {
                    continue;
                }

                var id = library.Name[..separator];
                var normalized = version.ToNormalizedString();
                packages.TryAdd(
                    $"{id}/{normalized}",
                    new(id, normalized)
                    {
                        Transitive = true
                    });
            }
        }
        catch (JsonException)
        {
            // A half-written assets file says nothing reliable
        }
    }
}
