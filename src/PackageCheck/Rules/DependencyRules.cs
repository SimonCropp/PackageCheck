namespace PackageCheck;

/// <summary>
/// Code that runs without the package it is in being used.
/// </summary>
/// <param name="Hooks">The ways it gets to run: while a project is built, or as npm installs the package.</param>
/// <param name="Actions">What the build files or install commands do.</param>
/// <param name="Capabilities">What the code they start can do.</param>
record RunningCode(IReadOnlyList<string> Hooks, IReadOnlyList<string> Actions, IReadOnlyList<Capability> Capabilities)
{
    public static RunningCode None { get; } = new([], [], []);
}

/// <summary>
/// What a dependency brings along. A project that installs a package gets its dependencies with it, and any
/// code of theirs that runs on installing or building runs as the package's own would.
/// </summary>
static class DependencyRules
{
    // These run whatever the package that depends on them says. Leaving analyzers out when packing has no
    // effect on a project that restores the package, and install.ps1 is run for everything in packages.config.
    static readonly string[] always = [BuildHook.Analyzers, BuildHook.InstallScripts];

    // These do nothing for a project that did not ask for the package itself
    static readonly string[] never = [BuildHook.SourceFiles, BuildHook.MsBuildSdk];

    /// <summary>
    /// The versions of a dependency that installing the package could give on the day it was published. More
    /// than one when it asks for different versions for different target frameworks.
    /// </summary>
    /// <remarks>
    /// npm gives the highest version that will do, which goes up with time. The one from that day is what the
    /// release was published with, and stays the same whenever it is asked for.
    /// </remarks>
    public static IReadOnlyList<string> Installed(PackageFacts facts, string dependency, IReadOnlyList<VersionInfo> versions, DateTimeOffset? published)
    {
        if (facts.Npm is { } npm)
        {
            var range = NpmRange.Parse(npm.Ranges.GetValueOrDefault(dependency));
            if (Highest(range, versions, published) is { } highest)
            {
                return [highest];
            }

            return [];
        }

        var all = versions
            .Select(_ => NuGetVersion.Parse(_.Version))
            .ToList();
        return Requests(facts, dependency)
            .Select(_ => VersionRange.Parse(_.Range).FindBestMatch(all))
            .OfType<NuGetVersion>()
            .Distinct()
            .Order()
            .Select(_ => _.ToNormalizedString())
            .ToList();
    }

    static string? Highest(NpmRange range, IReadOnlyList<VersionInfo> versions, DateTimeOffset? published)
    {
        var accepted = versions
            .Select(_ => (Info: _, Version: NuGetVersion.Parse(_.Version)))
            .Where(_ => range.Covers(_.Version))
            .ToList();
        var stable = accepted
            .Where(_ => !_.Version.IsPrerelease)
            .ToList();
        if (stable.Count > 0)
        {
            accepted = stable;
        }

        var available = accepted
            .Where(_ => published == null || _.Info.Published == null || _.Info.Published <= published)
            .ToList();
        if (available.Count > 0)
        {
            return available
                .MaxBy(_ => _.Version)
                .Info
                .Version;
        }

        // Packages made together are published one after another, and not always the dependency first
        return accepted
            .OrderBy(_ => _.Info.Published)
            .Select(_ => _.Info.Version)
            .FirstOrDefault();
    }

    static IEnumerable<NuGetRequest> Requests(PackageFacts facts, string dependency) =>
        (facts.NuGet?.Requests ?? [])
        .Where(_ => _.Id.Equals(dependency, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// What of a dependency runs for a project that has it only because of the package that depends on it.
    /// </summary>
    /// <param name="facts">The package that depends on it.</param>
    /// <param name="installed">The versions of the dependency that come with it.</param>
    public static RunningCode Running(PackageFacts facts, IReadOnlyList<PackageFacts> installed)
    {
        var hooks = new SortedSet<string>(StringComparer.Ordinal);
        var actions = new SortedSet<string>(StringComparer.Ordinal);
        var capabilities = new SortedSet<Capability>();
        foreach (var dependency in installed)
        {
            var (running, does) = Reaching(facts, dependency);
            hooks.UnionWith(running);
            actions.UnionWith(does);
            // An MSBuild file that only sets properties starts none of the code beside it
            if (does.Count > 0 || running.Any(_ => _ != BuildHook.MsBuildFiles))
            {
                capabilities.UnionWith(dependency.ToolCapabilities);
            }
        }

        return new(hooks.ToList(), actions.ToList(), capabilities.ToList());
    }

    static (IReadOnlyList<string> Hooks, IReadOnlyList<string> Actions) Reaching(PackageFacts facts, PackageFacts dependency)
    {
        // npm runs the install scripts of everything it installs
        if (facts.Npm != null)
        {
            return (dependency.BuildHooks, dependency.BuildActions);
        }

        var requests = Requests(facts, dependency.Id).ToList();
        if (requests.Any(_ => _.Build))
        {
            return (dependency.BuildHooks.Except(never).ToList(), dependency.BuildActions);
        }

        var hooks = dependency.BuildHooks.Intersect(always).ToList();
        if (dependency.NuGet is { } transitive && requests.Any(_ => _.BuildTransitive))
        {
            return (hooks.Union(transitive.TransitiveHooks).ToList(), transitive.TransitiveActions);
        }

        return (hooks, []);
    }
}
