namespace PackageCheck;

/// <param name="Packages">Each package version in use, once.</param>
/// <param name="Notes">What could not be worked out, each as something to print.</param>
record NpmPackages(IReadOnlyList<UsedPackage> Packages, IReadOnlyList<string> Notes);

/// <summary>
/// Finds the npm packages a repository uses. What each package.json asks for is nearly always a range, so
/// which version that came to is read from the lock file of whichever package manager the repository uses.
/// </summary>
sealed class NpmScanner(string root, bool transitive)
{
    sealed record Project(string File, string Folder, IReadOnlyList<NpmRequest> Requests);

    readonly List<Project> projects = [];
    readonly HashSet<string> names = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<string>> lockFiles = new(StringComparer.Ordinal);
    readonly Dictionary<string, NpmLock?> locks = new(StringComparer.Ordinal);
    readonly Dictionary<string, UsedPackage> packages = new(StringComparer.Ordinal);
    readonly SortedSet<string> notes = new(StringComparer.Ordinal);

    static readonly JsonDocumentOptions options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Takes note of a file in the repository, if it is one that says something about npm packages.
    /// </summary>
    public void Add(string file)
    {
        var name = Path.GetFileName(file);
        if (name == "package.json")
        {
            AddProject(file);
        }
        else if (name == "bun.lockb" || NpmLock.FileNames.Contains(name))
        {
            var folder = FolderOf(file);
            if (!lockFiles.TryGetValue(folder, out var files))
            {
                lockFiles[folder] = files = [];
            }

            files.Add(file);
        }
    }

    // From the root of the repository, with forward slashes. Empty for the root itself.
    string FolderOf(string file)
    {
        var folder = Path.GetRelativePath(root, Path.GetDirectoryName(file)!).Replace('\\', '/');
        if (folder == ".")
        {
            return "";
        }

        return folder;
    }

    void AddProject(string file)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file), options);
            var json = document.RootElement;
            if (json.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (Json.Text(json, "name") is { } name)
            {
                names.Add(name);
            }

            var requests = Requests(json, "dependencies", false)
                .Concat(Requests(json, "devDependencies", false))
                .Concat(Requests(json, "optionalDependencies", false))
                .Concat(Requests(json, "peerDependencies", true))
                // A library asks for its peers in two places, and what is said outside the peers is
                // what is installed for it
                .DistinctBy(_ => _.Name, StringComparer.Ordinal)
                .ToList();
            projects.Add(new(file, FolderOf(file), requests));
        }
        catch (JsonException)
        {
            // A template with placeholders in it, most often. Nothing can install from it.
        }
    }

    static IEnumerable<NpmRequest> Requests(JsonElement json, string group, bool peer)
    {
        if (Json.Object(json, group) is not { } listed)
        {
            return [];
        }

        return listed
            .EnumerateObject()
            .Where(_ => _.Value.ValueKind == JsonValueKind.String && _.Name.Length > 0)
            .Select(_ => new NpmRequest(_.Name, _.Value.GetString()!, peer))
            .ToList();
    }

    public NpmPackages Scan()
    {
        foreach (var project in projects)
        {
            Read(project);
        }

        // Taken last, so that a package something asks for by name is not said to have come in by itself
        if (transitive)
        {
            foreach (var package in locks.Values.OfType<NpmLock>().SelectMany(_ => _.Packages))
            {
                Use(package, true);
            }
        }

        return new(
            packages
                .Values
                .OrderBy(_ => _.Id, StringComparer.Ordinal)
                .ThenBy(_ => NuGetVersion.Parse(_.Version))
                .ToList(),
            notes.ToList());
    }

    void Read(Project project)
    {
        var governing = Governing(project);
        var unknown = new List<string>();
        foreach (var request in project.Requests)
        {
            var found = governing
                .Locks
                .Select(_ => _.Find(governing.Project, request))
                .OfType<LockedPackage>()
                .ToList();
            if (found.Count > 0)
            {
                foreach (var package in found)
                {
                    Use(package, false);
                }

                continue;
            }

            // What a library only expects to find is not something this repository uses
            if (request.Peer || names.Contains(request.Name))
            {
                continue;
            }

            var spec = NpmSpec.Parse(request.Name, request.Range);
            switch (spec.Kind)
            {
                case NpmSpecKind.Exact:
                    Use(new(spec.Id, spec.Value), false);
                    break;
                case NpmSpecKind.Outside:
                    Use(LockedPackage.From(spec.Id, null, request.Range, null), false);
                    break;
                case NpmSpecKind.Range:
                    unknown.Add(request.Name);
                    break;
            }
        }

        if (unknown.Count == 0)
        {
            return;
        }

        var file = project.Folder.Length == 0 ? "package.json" : $"{project.Folder}/package.json";
        var listed = unknown.Count <= 5
            ? string.Join(", ", unknown)
            : $"{string.Join(", ", unknown.Take(5))} and {unknown.Count - 5} more";
        var why = governing.Locks.Count == 0
            ? "has no lock file that says which versions it gets"
            : "asks for packages its lock file does not have";
        notes.Add($"{file} {why}, so these were not measured: {listed}");
    }

    // The nearest lock file, going up from the package.json, that is for it. Those of several package
    // managers side by side all count, since which one is used cannot be told.
    (IReadOnlyList<NpmLock> Locks, string Project) Governing(Project project)
    {
        for (var folder = project.Folder;; folder = folder[..Math.Max(0, folder.LastIndexOf('/'))])
        {
            var relative = folder.Length == 0 ? project.Folder : project.Folder[folder.Length..].TrimStart('/');
            var found = Load(folder)
                .Where(_ => _.Covers(relative, project.Requests))
                .ToList();
            if (found.Count > 0)
            {
                return (found, relative);
            }

            if (folder.Length == 0)
            {
                return ([], "");
            }
        }
    }

    IEnumerable<NpmLock> Load(string folder)
    {
        if (!lockFiles.TryGetValue(folder, out var files))
        {
            yield break;
        }

        // npm does not look at the other when this one is there
        var shrinkwrapped = files.Any(_ => Path.GetFileName(_) == "npm-shrinkwrap.json");
        foreach (var file in files.Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(file);
            if (name == "package-lock.json" && shrinkwrapped)
            {
                continue;
            }

            if (!locks.TryGetValue(file, out var read))
            {
                var path = folder.Length == 0 ? name : $"{folder}/{name}";
                if (name == "bun.lockb")
                {
                    // Side by side with the text form, it says nothing more
                    if (!files.Any(_ => Path.GetFileName(_) == "bun.lock"))
                    {
                        notes.Add($"{path} is in the binary form bun used before 1.2, which is not read. Running 'bun install --save-text-lockfile' writes one that is.");
                    }
                }
                else
                {
                    read = NpmLock.ReadFile(file);
                    if (read == null)
                    {
                        notes.Add($"{path} could not be read");
                    }
                }

                locks[file] = read;
            }

            if (read != null)
            {
                yield return read;
            }
        }
    }

    void Use(LockedPackage package, bool isTransitive)
    {
        if (package.Local)
        {
            return;
        }

        // Nothing on npm is called this, and a name is written into the snapshot as it is
        if (!NpmName.IsValid(package.Id))
        {
            notes.Add($"{PlainText.OneLine(package.Id) ?? "a package with no name"} is not a name npm allows, so it was not measured");
            return;
        }

        packages.TryAdd(
            $"{package.Id}/{package.Version}/{package.Source}",
            new(package.Id, package.Version)
            {
                Ecosystem = Ecosystem.Npm,
                Transitive = isTransitive,
                Source = package.Source,
                Hash = package.Source == null ? null : package.Hash
            });
    }
}
