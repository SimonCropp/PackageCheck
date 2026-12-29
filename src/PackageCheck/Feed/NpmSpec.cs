namespace PackageCheck;

enum NpmSpecKind
{
    /// <summary>
    /// One version, given exactly.
    /// </summary>
    Exact,

    /// <summary>
    /// A range or a tag. Which version that is depends on the day it is asked.
    /// </summary>
    Range,

    /// <summary>
    /// Somewhere else in the same repository.
    /// </summary>
    Local,

    /// <summary>
    /// A git repository or an address that npm does not serve.
    /// </summary>
    Outside
}

/// <summary>
/// What a package.json asks for: the right hand side of "lodash": "^4.17.0".
/// </summary>
/// <param name="Kind">How the package is asked for.</param>
/// <param name="Id">The package, which an alias names on the right hand side.</param>
/// <param name="Value">The version, the range, or where the package is fetched from.</param>
partial record NpmSpec(NpmSpecKind Kind, string Id, string Value)
{
    // "acme/widget", which npm takes to be on GitHub
    [System.Text.RegularExpressions.GeneratedRegex(@"^[\w-][\w.-]*/[\w.-]+(#.*)?$")]
    private static partial System.Text.RegularExpressions.Regex GitHubShorthand();

    [System.Text.RegularExpressions.GeneratedRegex("://[^/@]*@")]
    private static partial System.Text.RegularExpressions.Regex Credentials();

    // What git takes for an address over ssh, less the account: github.com:acme/widget. A port is not a path.
    [System.Text.RegularExpressions.GeneratedRegex(@"^([\w-]+(?:\.[\w-]+)+):(?!/|\d+(?:/|$))(.+)$")]
    private static partial System.Text.RegularExpressions.Regex HostAndPath();

    static readonly string[] archives = [".tgz", ".tar.gz", ".tar"];

    static readonly Dictionary<string, string> hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["github:"] = "https://github.com/",
        ["gitlab:"] = "https://gitlab.com/",
        ["bitbucket:"] = "https://bitbucket.org/",
        ["gist:"] = "https://gist.github.com/"
    };

    static readonly string[] localPrefixes = ["file:", "link:", "portal:", "workspace:", "./", "../", "/", "~/"];

    public static NpmSpec Parse(string name, string value)
    {
        value = value.Trim();
        if (value.StartsWith("npm:", StringComparison.OrdinalIgnoreCase))
        {
            var target = value[4..];
            // The first character of a scoped name is an @ as well
            var separator = target.IndexOf('@', Math.Min(1, target.Length));
            if (separator > 0)
            {
                return Parse(target[..separator], target[(separator + 1)..]);
            }

            // Yarn writes the range of an ordinary package this way too
            return Parse(name, target);
        }

        if (localPrefixes.Any(_ => value.StartsWith(_, StringComparison.OrdinalIgnoreCase)))
        {
            return new(NpmSpecKind.Local, name, value);
        }

        if (value.Contains("://", StringComparison.Ordinal) ||
            value.StartsWith("git@", StringComparison.OrdinalIgnoreCase) ||
            hosts.Keys.Any(_ => value.StartsWith(_, StringComparison.OrdinalIgnoreCase)) ||
            GitHubShorthand().IsMatch(value))
        {
            return new(NpmSpecKind.Outside, name, Place(value));
        }

        var exact = value.TrimStart('=', 'v', ' ');
        // "4" and "4.17" are ranges to npm: any 4, and any 4.17
        if (exact.Split('-', '+')[0].Count(_ => _ == '.') == 2 &&
            NuGetVersion.TryParse(exact, out var version))
        {
            return new(NpmSpecKind.Exact, name, version.ToNormalizedString());
        }

        return new(NpmSpecKind.Range, name, value.Length == 0 ? "*" : value);
    }

    /// <summary>
    /// Where something outside npm is fetched from, without what changes from one release to the next (a
    /// commit, a query) and without anything secret (a name and password in the address).
    /// </summary>
    public static string Place(string address)
    {
        address = address.Trim();
        var end = address.IndexOfAny(['#', '?']);
        if (end >= 0)
        {
            address = address[..end];
        }

        address = Credentials().Replace(ExpandHost(address)!, "://");
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            // Where GitHub serves the files of one commit from
            if (uri.Host.Equals("codeload.github.com", StringComparison.OrdinalIgnoreCase) && segments.Length >= 2)
            {
                address = $"https://github.com/{segments[0]}/{segments[1]}";
            }
            // The address of one file has its version in it, and a registry's has a hash as well
            else if (archives.Any(_ => uri.AbsolutePath.EndsWith(_, StringComparison.OrdinalIgnoreCase)) ||
                     segments.Contains("-") ||
                     segments.Contains("download"))
            {
                address = uri.GetLeftPart(UriPartial.Authority);
            }
        }

        return PlainText.OneLine(RepositoryUrl.Normalize(address)) ?? "an address that is not given";
    }

    /// <summary>
    /// npm's short forms for well known hosts, written out: "github:acme/widget" and "acme/widget".
    /// </summary>
    public static string? ExpandHost(string? address)
    {
        if (address == null)
        {
            return null;
        }

        foreach (var (prefix, host) in hosts)
        {
            if (address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return $"{host}{address[prefix.Length..]}";
            }
        }

        if (GitHubShorthand().IsMatch(address))
        {
            return $"https://github.com/{address}";
        }

        if (HostAndPath().Match(address) is {Success: true} match)
        {
            return $"https://{match.Groups[1].Value}/{match.Groups[2].Value}";
        }

        return address;
    }
}

/// <summary>
/// What installing a package brings along with it.
/// </summary>
/// <param name="Ranges">The packages npm serves, and which versions of each are asked for.</param>
/// <param name="Outside">Those fetched from elsewhere, each with where from.</param>
record NpmDependencies(IReadOnlyDictionary<string, string> Ranges, IReadOnlyList<string> Outside)
{
    public static NpmDependencies None { get; } = new(new Dictionary<string, string>(), []);

    /// <summary>
    /// The packages npm serves, by id.
    /// </summary>
    public IReadOnlyList<string> Packages =>
        Ranges
            .Keys
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Reads the dependencies out of a package.json, or out of npm's copy of one. A peer dependency counts
    /// unless it is optional, since npm installs it along with the package.
    /// </summary>
    public static NpmDependencies Read(JsonElement root)
    {
        var packages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var outside = new SortedSet<string>(StringComparer.Ordinal);
        var peers = Json.Object(root, "peerDependenciesMeta");
        foreach (var group in (string[]) ["dependencies", "optionalDependencies", "peerDependencies"])
        {
            if (Json.Object(root, group) is not { } listed)
            {
                continue;
            }

            foreach (var item in listed.EnumerateObject())
            {
                if (item.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                if (group == "peerDependencies" &&
                    peers is { } known &&
                    Json.Object(known, item.Name) is { } peer &&
                    peer.TryGetProperty("optional", out var optional) &&
                    optional.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                var spec = NpmSpec.Parse(item.Name, item.Value.GetString()!);
                if (spec.Kind == NpmSpecKind.Outside)
                {
                    outside.Add($"{PlainText.OneLine(item.Name)} (from {spec.Value})");
                }
                else if (PlainText.OneLine(spec.Id) is { } id)
                {
                    Add(packages, id, spec.Value);
                }
            }
        }

        return new(packages, outside.ToList());
    }

    // Asked for in two places, either of them can be the one that decides
    static void Add(SortedDictionary<string, string> packages, string id, string range)
    {
        if (!packages.TryGetValue(id, out var known))
        {
            packages[id] = range;
        }
        else if (known != range)
        {
            packages[id] = $"{known} || {range}";
        }
    }

    public NpmDependencies With(NpmDependencies other)
    {
        var packages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, range) in Ranges.Concat(other.Ranges))
        {
            Add(packages, id, range);
        }

        return new(
            packages,
            Outside
                .Union(other.Outside, StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList());
    }
}
