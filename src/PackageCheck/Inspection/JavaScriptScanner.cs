namespace PackageCheck;

/// <param name="Capabilities">What the scripts reached can do.</param>
/// <param name="Obfuscated">Whether any of them has been made hard to read on purpose.</param>
/// <param name="Unread">Whether any of them could not be read.</param>
record JavaScriptReach(IReadOnlySet<Capability> Capabilities, bool Obfuscated, bool Unread);

/// <summary>
/// Works out what the JavaScript in a package can do, counting only scripts that something outside the
/// package can cause to run. Tests, examples and build scripts that were published along with a package
/// give it no capability.
/// </summary>
/// <remarks>
/// Starts from the files package.json names and follows what each imports. What a package gets from its
/// dependencies is theirs and is not counted, the same as for an assembly. A file that is imported by a
/// name worked out as the script runs is not found, and that the script does so is itself a capability.
/// </remarks>
sealed class JavaScriptScanner(IReadOnlyDictionary<string, string?> files, JsonElement packageJson)
{
    static readonly string[] extensions = ["", ".js", ".cjs", ".mjs", "/index.js", "/index.cjs", "/index.mjs"];

    readonly Dictionary<string, JavaScriptFile> read = new(StringComparer.Ordinal);
    readonly Dictionary<string, JsonDocument?> manifests = new(StringComparer.Ordinal);

    /// <summary>
    /// The files that whoever installs the package can import or run by the package's own account.
    /// </summary>
    public IReadOnlyList<string> EntryPoints()
    {
        var named = new List<string>();
        named.AddRange(MainFiles(packageJson));
        if (packageJson.TryGetProperty("exports", out var exports))
        {
            foreach (var target in Targets(exports))
            {
                named.AddRange(Expand(target));
            }
        }

        if (packageJson.TryGetProperty("bin", out var programs))
        {
            named.AddRange(Targets(programs));
        }

        return named
            .Select(_ => Resolve(_, ""))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    static IEnumerable<string> MainFiles(JsonElement manifest)
    {
        var main = Json.Text(manifest, "main");
        if (string.IsNullOrWhiteSpace(main))
        {
            // What is used when nothing is said
            main = "index.js";
        }

        yield return main;

        // Bundlers prefer these over "main"
        if (Json.Text(manifest, "module") is {Length: > 0} module)
        {
            yield return module;
        }

        if (manifest.TryGetProperty("browser", out var browser))
        {
            foreach (var target in Targets(browser))
            {
                yield return target;
            }
        }
    }

    // Every path in a value that nests by condition: "exports" does, and "bin" and "browser" are simpler
    // forms of the same. Type definitions are not run.
    static IEnumerable<string> Targets(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                yield return value.GetString()!;
                break;
            case JsonValueKind.Array:
                foreach (var target in value.EnumerateArray().SelectMany(Targets))
                {
                    yield return target;
                }

                break;
            case JsonValueKind.Object:
                foreach (var target in value.EnumerateObject().Where(_ => _.Name != "types").SelectMany(_ => Targets(_.Value)))
                {
                    yield return target;
                }

                break;
        }
    }

    // "./features/*.js" stands for every file it fits
    IEnumerable<string> Expand(string target)
    {
        var star = target.IndexOf('*');
        if (star < 0)
        {
            return [target];
        }

        var before = Normalize(target[..star], "", true);
        var after = target[(star + 1)..];
        if (before == null)
        {
            return [];
        }

        return files
            .Keys
            .Where(_ => _.Length >= before.Length + after.Length &&
                        _.StartsWith(before, StringComparison.Ordinal) &&
                        _.EndsWith(after, StringComparison.Ordinal) &&
                        IsScript(_) &&
                        !_.StartsWith("node_modules/", StringComparison.Ordinal));
    }

    static bool IsScript(string path) =>
        Path.GetExtension(path) is ".js" or ".cjs" or ".mjs";

    /// <param name="entries">Where to start, as paths from the root of the package.</param>
    /// <param name="code">Code to start from that is in no file.</param>
    public JavaScriptReach Follow(IEnumerable<string> entries, IEnumerable<string>? code = null)
    {
        var capabilities = new HashSet<Capability>();
        var obfuscated = false;
        var unread = false;
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>();

        void Take(JavaScriptFile file, string directory)
        {
            capabilities.UnionWith(file.Capabilities);
            obfuscated |= file.Obfuscated;
            unread |= file.Unread;
            foreach (var name in file.Imports)
            {
                if (Find(name, directory) is { } path && reached.Add(path))
                {
                    pending.Enqueue(path);
                }
            }
        }

        foreach (var text in code ?? [])
        {
            Take(JavaScriptFile.Read(text, false), "");
        }

        foreach (var entry in entries)
        {
            if (Resolve(entry, "") is { } path && reached.Add(path))
            {
                pending.Enqueue(path);
            }
        }

        while (pending.TryDequeue(out var path))
        {
            // Data is imported as well as code
            if (path.EndsWith("package.json", StringComparison.Ordinal))
            {
                continue;
            }

            if (files[path] is { } text && text.StartsWith("#!", StringComparison.Ordinal) && !IsForNode(text))
            {
                // A script for a shell, which is there to run other programs
                capabilities.Add(Capability.Processes);
                continue;
            }

            Take(Read(path), DirectoryOf(path));
        }

        return new(capabilities, obfuscated, unread);
    }

    static bool IsForNode(string text)
    {
        var end = text.IndexOf('\n');
        var line = end < 0 ? text : text[..end];
        return line.Contains("node", StringComparison.Ordinal) ||
               line.Contains("bun", StringComparison.Ordinal) ||
               line.Contains("deno", StringComparison.Ordinal);
    }

    JavaScriptFile Read(string path)
    {
        if (read.TryGetValue(path, out var known))
        {
            return known;
        }

        var file = files[path] is { } text
            ? JavaScriptFile.Read(text, IsModule(path))
            : JavaScriptFile.Unreadable;
        read[path] = file;
        return file;
    }

    bool IsModule(string path)
    {
        switch (Path.GetExtension(path))
        {
            case ".mjs":
                return true;
            case ".cjs":
                return false;
        }

        // The nearest package.json says, and a package can have more than one
        for (var directory = DirectoryOf(path);; directory = DirectoryOf(directory))
        {
            if (Manifest(directory) is { } manifest)
            {
                return Json.Text(manifest, "type") == "module";
            }

            if (directory.Length == 0)
            {
                return Json.Text(packageJson, "type") == "module";
            }
        }
    }

    JsonElement? Manifest(string directory)
    {
        if (directory.Length == 0)
        {
            return packageJson;
        }

        var path = $"{directory}/package.json";
        if (!manifests.TryGetValue(path, out var manifest))
        {
            if (files.GetValueOrDefault(path) is { } text)
            {
                try
                {
                    manifest = JsonDocument.Parse(text);
                }
                catch (JsonException)
                {
                    // Node could not use it either
                }
            }

            manifests[path] = manifest;
        }

        if (manifest?.RootElement is {ValueKind: JsonValueKind.Object} root)
        {
            return root;
        }

        return null;
    }

    /// <summary>
    /// The file in this package that an import leads to. Null when it leads out of the package.
    /// </summary>
    string? Find(string name, string directory)
    {
        if (name.StartsWith('.') || name.StartsWith('/'))
        {
            return Resolve(name, directory);
        }

        // "#internal", which package.json maps to a file
        if (name.StartsWith('#'))
        {
            if (Json.Object(packageJson, "imports") is { } imports)
            {
                foreach (var item in imports.EnumerateObject())
                {
                    var star = item.Name.IndexOf('*');
                    var fits = star < 0
                        ? item.Name == name
                        : name.StartsWith(item.Name[..star], StringComparison.Ordinal);
                    if (fits)
                    {
                        var rest = star < 0 ? "" : name[star..];
                        return Targets(item.Value)
                            .Select(_ => Resolve(_.Replace("*", rest), ""))
                            .FirstOrDefault(_ => _ != null);
                    }
                }
            }

            return null;
        }

        // A dependency published inside this package is this package's own code
        for (var from = directory;; from = DirectoryOf(from))
        {
            var root = from.Length == 0 ? "node_modules" : $"{from}/node_modules";
            if (Resolve(name, root) is { } bundled)
            {
                return bundled;
            }

            if (from.Length == 0)
            {
                return null;
            }
        }
    }

    // Tried in the order Node tries them
    string? Resolve(string name, string directory)
    {
        if (Normalize(name, directory, false) is not { } path)
        {
            return null;
        }

        if (path.Length > 0)
        {
            if (Manifest(path) is { } manifest && !files.ContainsKey(path))
            {
                foreach (var main in MainFiles(manifest))
                {
                    if (Normalize(main, path, false) is { } inside && Complete(inside) is { } found)
                    {
                        return found;
                    }
                }
            }

            return Complete(path);
        }

        return Complete("index.js");
    }

    string? Complete(string path) =>
        extensions
            .Select(_ => $"{path}{_}")
            .FirstOrDefault(files.ContainsKey);

    static string DirectoryOf(string path)
    {
        var slash = path.LastIndexOf('/');
        if (slash < 0)
        {
            return "";
        }

        return path[..slash];
    }

    static string? Normalize(string name, string directory, bool keepsEnd)
    {
        var segments = new List<string>(directory.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var segment in name.Split('?')[0].Split('/'))
        {
            if (segment is "" or ".")
            {
                continue;
            }

            if (segment != "..")
            {
                segments.Add(segment);
                continue;
            }

            if (segments.Count == 0)
            {
                // Outside the package
                return null;
            }

            segments.RemoveAt(segments.Count - 1);
        }

        var path = string.Join('/', segments);
        if (keepsEnd && name.EndsWith('/') && path.Length > 0)
        {
            return $"{path}/";
        }

        return path;
    }
}
