using YamlDotNet.RepresentationModel;

namespace PackageCheck;

/// <summary>
/// pnpm-lock.yaml. It says outright what each project gets, and has spelled that differently over time:
/// "/lodash/4.17.21" (pnpm 6 and 7), "/lodash@4.17.21" (8), and "lodash@4.17.21" (9 and later).
/// </summary>
sealed class PnpmLock : NpmLock
{
    static readonly string[] groups = ["dependencies", "devDependencies", "optionalDependencies"];

    readonly Dictionary<string, LockedPackage> packages = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<string, LockedPackage>> projects = new(StringComparer.Ordinal);

    public static NpmLock? Read(string text)
    {
        var documents = Yaml.Read(text);
        if (!documents.Any(_ => Yaml.Text(_, "lockfileVersion") != null))
        {
            return null;
        }

        var result = new PnpmLock();
        // pnpm can put what it needs for itself in a document of its own ahead of the rest
        foreach (var document in documents)
        {
            foreach (var (key, value) in Yaml.Entries(document, "packages"))
            {
                result.packages[WithoutPeers(key)] = ReadPackage(key, value);
            }

            foreach (var (key, value) in Yaml.Entries(document, "importers"))
            {
                result.AddProject(key == "." ? "" : key, value);
            }

            // One project has no list of them
            if (Yaml.Get(document, "importers") == null)
            {
                result.AddProject("", document);
            }
        }

        return result;
    }

    void AddProject(string project, YamlNode value)
    {
        if (!projects.TryGetValue(project, out var found))
        {
            projects[project] = found = new(StringComparer.Ordinal);
        }

        foreach (var (name, entry) in groups.SelectMany(_ => Yaml.Entries(value, _)))
        {
            if (((entry as YamlScalarNode)?.Value ?? Yaml.Text(entry, "version")) is { } reference)
            {
                found[name] = Resolve(name, reference);
            }
        }
    }

    // What a package was built against follows its version: "18.2.0(react@18.2.0)", and before that
    // "18.2.0_react@18.2.0"
    static string WithoutPeers(string reference)
    {
        var end = reference.IndexOf('(');
        if (end < 0)
        {
            return reference;
        }

        return reference[..end];
    }

    static string? ExactWithoutPeers(string version) =>
        LockedPackage.Exact(version.Split('_')[0]);

    LockedPackage Resolve(string name, string reference)
    {
        reference = WithoutPeers(reference);
        if (ExactWithoutPeers(reference) is { } version)
        {
            string[] spellings = [$"{name}@{version}", $"/{name}@{version}", $"/{name}/{reference}"];
            foreach (var spelling in spellings)
            {
                if (packages.TryGetValue(spelling, out var listed))
                {
                    return listed;
                }
            }

            return new(name, version);
        }

        // An alias gives the key of the package it stands for, and an address the address
        if (packages.TryGetValue(reference, out var package) ||
            packages.TryGetValue($"{name}@{reference}", out package))
        {
            return package;
        }

        if (Split(reference) is var (id, exact))
        {
            return new(id, exact);
        }

        return LockedPackage.From(name, null, reference, null);
    }

    static LockedPackage ReadPackage(string key, YamlNode value)
    {
        key = WithoutPeers(key);
        var resolution = value is YamlMappingNode mapping ? Yaml.Get(mapping, "resolution") : null;
        var tarball = Yaml.Text(resolution, "tarball");
        var hash = Yaml.Text(resolution, "integrity");
        if (Split(key) is var (id, version))
        {
            return LockedPackage.From(id, version, tarball, hash);
        }

        // Fetched from an address, which is then what follows the name
        var separator = key.IndexOf('@', Math.Min(1, key.Length));
        var name = key;
        var address = key;
        if (separator > 0)
        {
            name = key[..separator];
            address = key[(separator + 1)..];
        }

        name = Yaml.Text(value, "name") ?? name;
        if (Yaml.Text(resolution, "repo") is { } repository)
        {
            address = $"{repository}#{Yaml.Text(resolution, "commit")}";
        }
        else if (tarball != null)
        {
            address = tarball;
        }
        else if (Yaml.Text(resolution, "directory") is { } directory)
        {
            address = $"file:{directory}";
        }

        var exact = LockedPackage.Exact(Yaml.Text(value, "version"));
        return LockedPackage.From(name, exact, address, hash);
    }

    // The id and version in a key, in whichever of its spellings. Null when it holds something else.
    static (string Id, string Version)? Split(string key)
    {
        key = key.TrimStart('/');
        // The oldest spelling is looked for first, since what follows its version can hold an @ as well:
        // widget/1.4.2_react@19.0.0. The version is the second segment, or the third after a scope.
        var segments = key.Split('/');
        var length = key.StartsWith('@') ? 2 : 1;
        if (segments.Length > length && ExactWithoutPeers(segments[length]) is { } older)
        {
            return (string.Join('/', segments.Take(length)), older);
        }

        var separator = key.IndexOf('@', Math.Min(1, key.Length));
        if (separator > 0 && LockedPackage.Exact(key[(separator + 1)..]) is { } version)
        {
            return (key[..separator], version);
        }

        return null;
    }

    public override IEnumerable<LockedPackage> Packages => packages.Values;

    public override bool Covers(string project, IReadOnlyList<NpmRequest> requests) =>
        projects.ContainsKey(project);

    public override LockedPackage? Find(string project, NpmRequest request) =>
        projects
            .GetValueOrDefault(project)?
            .GetValueOrDefault(request.Name);
}
