namespace PackageCheck;

/// <summary>
/// yarn.lock, in the form of its own that Yarn 1 writes, and in the YAML that later versions write. Both
/// file each package under everything that was asked for and led to it: "lodash@^4.0.0, lodash@^4.17.0".
/// </summary>
sealed class YarnLock : NpmLock
{
    readonly Dictionary<string, LockedPackage> requests = new(StringComparer.Ordinal);
    readonly HashSet<string>? projects;

    // By name of the catalog and then of the package: which range that stands for
    readonly Dictionary<(string Catalog, string Name), string> catalogs = [];

    YarnLock(HashSet<string>? projects) =>
        this.projects = projects;

    public static NpmLock? Read(string text)
    {
        const string mark = "__metadata:";
        if (text.StartsWith(mark, StringComparison.Ordinal) ||
            text.Contains($"\n{mark}", StringComparison.Ordinal))
        {
            return ReadYaml(text);
        }

        if (text.Contains("yarn lockfile v1", StringComparison.Ordinal))
        {
            return ReadClassic(text);
        }

        return null;
    }

    /// <summary>
    /// Ranges can be kept in one place, in the settings of Yarn. A package.json then says "catalog:", or
    /// "catalog:name" for one of several, and the lock file goes by the range.
    /// </summary>
    public void ReadCatalogs(string settings)
    {
        foreach (var root in Yaml.Read(settings))
        {
            AddCatalog("", Yaml.Entries(root, "catalog"));
            foreach (var (name, value) in Yaml.Entries(root, "catalogs"))
            {
                if (value is YamlDotNet.RepresentationModel.YamlMappingNode entries)
                {
                    AddCatalog(name, Yaml.Entries(entries));
                }
            }
        }
    }

    void AddCatalog(string catalog, IEnumerable<(string Key, YamlDotNet.RepresentationModel.YamlNode Value)> entries)
    {
        foreach (var (name, value) in entries)
        {
            if (value is YamlDotNet.RepresentationModel.YamlScalarNode {Value: { } range})
            {
                catalogs[(catalog, name)] = range;
            }
        }
    }

    static YarnLock ReadYaml(string text)
    {
        var projects = new HashSet<string>(StringComparer.Ordinal);
        var result = new YarnLock(projects);
        foreach (var (key, value) in Yaml.Read(text).SelectMany(Yaml.Entries))
        {
            if (Yaml.Text(value, "resolution") is not { } resolution)
            {
                continue;
            }

            var separator = resolution.IndexOf('@', Math.Min(1, resolution.Length));
            if (separator < 0)
            {
                continue;
            }

            var id = resolution[..separator];
            var reference = resolution[(separator + 1)..];
            var version = LockedPackage.Exact(Yaml.Text(value, "version"));
            LockedPackage package;
            if (reference.StartsWith("workspace:", StringComparison.Ordinal))
            {
                var folder = reference["workspace:".Length..];
                projects.Add(folder == "." ? "" : folder);
                package = new(id, "0.0.0")
                {
                    Local = true
                };
            }
            else if (version != null &&
                     (reference.StartsWith("npm:", StringComparison.Ordinal) ||
                      reference.StartsWith("patch:", StringComparison.Ordinal)))
            {
                // One from a registry that is not the usual one has the address after the version
                const string mark = "__archiveUrl=";
                var archive = reference.IndexOf(mark, StringComparison.Ordinal);
                package = LockedPackage.From(id, version, archive < 0 ? null : Uri.UnescapeDataString(reference[(archive + mark.Length)..]), null);
            }
            else
            {
                package = LockedPackage.From(id, version, reference, null);
            }

            result.Add(key.Split(", "), package);
        }

        return result;
    }

    static YarnLock ReadClassic(string text)
    {
        var result = new YarnLock(null);
        string[] names = [];
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);

        void Finish()
        {
            if (names.Length > 0 && LockedPackage.Exact(fields.GetValueOrDefault("version")) is { } version)
            {
                var separator = names[0].IndexOf('@', 1);
                var id = NpmSpec.Parse(names[0][..separator], names[0][(separator + 1)..]).Id;
                result.Add(names, LockedPackage.From(id, version, fields.GetValueOrDefault("resolved"), fields.GetValueOrDefault("integrity")));
            }

            names = [];
            fields.Clear();
        }

        foreach (var line in text.Split('\n').Select(_ => _.TrimEnd('\r', ' ')))
        {
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line[0] != ' ')
            {
                Finish();
                names = line
                    .TrimEnd(':')
                    .Split(", ")
                    .Select(Unquote)
                    .Where(_ => _.IndexOf('@', Math.Min(1, _.Length)) > 0)
                    .ToArray();
                continue;
            }

            // Two spaces in is about the package. Four is about what it depends on.
            if (line.StartsWith("  ", StringComparison.Ordinal) && line[2] != ' ')
            {
                var field = line.Trim();
                var space = field.IndexOf(' ');
                if (space > 0)
                {
                    fields[Unquote(field[..space])] = Unquote(field[(space + 1)..]);
                }
            }
        }

        Finish();
        return result;
    }

    static string Unquote(string text) =>
        text.Trim().Trim('"');

    void Add(IEnumerable<string> names, LockedPackage package)
    {
        foreach (var name in names)
        {
            requests[name] = package;
        }
    }

    public override IEnumerable<LockedPackage> Packages => requests.Values.Distinct();

    // Yarn 1 does not list the projects a lock file is for
    public override bool Covers(string project, IReadOnlyList<NpmRequest> asked)
    {
        if (projects != null)
        {
            return projects.Contains(project);
        }

        return project.Length == 0 ||
               asked.Any(_ => requests.ContainsKey($"{_.Name}@{_.Range}"));
    }

    public override LockedPackage? Find(string project, NpmRequest request)
    {
        const string mark = "catalog:";
        if (request.Range.StartsWith(mark, StringComparison.Ordinal) &&
            catalogs.TryGetValue((request.Range[mark.Length..], request.Name), out var range))
        {
            request = request with
            {
                Range = range
            };
        }

        if (requests.TryGetValue($"{request.Name}@{request.Range}", out var found) ||
            requests.TryGetValue($"{request.Name}@npm:{request.Range}", out found))
        {
            return found;
        }

        // What was asked for can have been replaced on the way, by "resolutions" or a patch. With one
        // version of the package in the file there is no question which it was.
        var prefix = $"{request.Name}@";
        var candidates = requests
            .Where(_ => _.Key.StartsWith(prefix, StringComparison.Ordinal))
            .Select(_ => _.Value)
            .Distinct()
            .Take(2)
            .ToList();
        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        return null;
    }
}
