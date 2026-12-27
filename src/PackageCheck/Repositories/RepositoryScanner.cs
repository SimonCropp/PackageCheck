namespace PackageCheck;

public record UsedPackage(string Id, string Version)
{
    /// <summary>
    /// True when nothing in the repository asks for the package by name: it came in as a dependency.
    /// </summary>
    public bool Transitive { get; init; }
}

/// <param name="Directory">The root of the repository.</param>
/// <param name="Name">The name of that directory.</param>
/// <param name="Packages">Each package version the repository uses, once.</param>
/// <param name="Unresolved">Package ids whose version could not be worked out from the files alone.</param>
public record RepositoryPackages(string Directory, string Name, IReadOnlyList<UsedPackage> Packages, IReadOnlyList<string> Unresolved);

/// <summary>
/// Finds the NuGet packages a repository uses by reading its files. Nothing is built or restored.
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
        "packages",
        "nugets",
        "artifacts",
        "TestResults"
    };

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
    /// <param name="transitive">Also report packages that restored projects pulled in as dependencies.</param>
    public static RepositoryPackages Scan(string directory, bool transitive = false)
    {
        directory = Path.GetFullPath(directory);
        var declared = new List<(string Id, string Version)>();
        var projects = new List<(string Path, XDocument Document)>();

        foreach (var file in EnumerateFiles(directory))
        {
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

        return new(
            directory,
            Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            packages
                .Values
                .OrderBy(_ => _.Id, StringComparer.OrdinalIgnoreCase)
                .ThenBy(_ => NuGetVersion.Parse(_.Version))
                .ToList(),
            unresolved.ToList());
    }

    static IEnumerable<string> EnumerateFiles(string directory)
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.TryPop(out var current))
        {
            foreach (var file in Directory.EnumerateFiles(current))
            {
                yield return file;
            }

            foreach (var child in Directory.EnumerateDirectories(current))
            {
                if (skippedDirectories.Contains(Path.GetFileName(child)) ||
                    File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                pending.Push(child);
            }
        }
    }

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
