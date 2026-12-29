namespace PackageCheck;

/// <summary>
/// Reads a .nupkg and reports what is in it. Needs no network unless symbols have to be fetched.
/// </summary>
public static class PackageInspector
{
    static readonly string[] buildFolders = ["build", "buildtransitive", "buildmultitargeting", "buildcrosstargeting", "sdk", "tasks"];
    static readonly string[] installScripts = ["init.ps1", "install.ps1", "uninstall.ps1"];
    static readonly string[] managedExtensions = [".dll", ".exe", ".winmd"];
    static readonly string[] nativeExtensions = [".so", ".dylib", ".a", ".node"];
    static readonly string[] sourceExtensions = [".cs", ".vb", ".fs", ".pp"];

    enum Surface
    {
        Runtime,
        Reference,
        Tools
    }

    /// <param name="package">A seekable stream over the .nupkg.</param>
    /// <param name="openSymbols">Opens the matching .snupkg. Called only when assemblies ship without symbols.</param>
    /// <param name="cancel">Stops the read.</param>
    public static async Task<PackageFacts> Inspect(Stream package, Func<Task<Stream?>>? openSymbols = null, Cancel cancel = default)
    {
        using var reader = new PackageArchiveReader(package, true);
        var nuspec = reader.NuspecReader;
        var identity = nuspec.GetIdentity();
        var packageTypes = nuspec.GetPackageTypes().Select(_ => _.Name).ToList();
        var isTool = packageTypes.Contains("DotnetTool", StringComparer.OrdinalIgnoreCase);
        var files = reader.GetFiles().ToList();

        var hooks = new SortedSet<string>(StringComparer.Ordinal);
        var actions = new SortedSet<string>(StringComparer.Ordinal);
        var transitiveHooks = new SortedSet<string>(StringComparer.Ordinal);
        var transitiveActions = new SortedSet<string>(StringComparer.Ordinal);
        var importsOthers = false;
        var runtime = new List<AssemblyFacts>();
        var tools = new List<AssemblyFacts>();
        var native = false;

        if (packageTypes.Contains("MSBuildSdk", StringComparer.OrdinalIgnoreCase))
        {
            hooks.Add(BuildHook.MsBuildSdk);
        }

        foreach (var file in files)
        {
            var segments = file.Split('/');
            var top = segments[0].ToLowerInvariant();
            var name = segments[^1].ToLowerInvariant();
            var extension = Path.GetExtension(name);

            if (buildFolders.Contains(top) && extension is ".props" or ".targets")
            {
                await using var stream = reader.GetStream(file);
                var scan = ScanBuildFile(stream);
                hooks.UnionWith(scan.Hooks);
                actions.UnionWith(scan.Actions);
                if (top == "sdk")
                {
                    hooks.Add(BuildHook.MsBuildSdk);
                }
                else if (!scan.Inert)
                {
                    hooks.Add(BuildHook.MsBuildFiles);
                }

                if (top == "buildtransitive" && !scan.Inert)
                {
                    transitiveHooks.Add(BuildHook.MsBuildFiles);
                    transitiveHooks.UnionWith(scan.Hooks);
                    transitiveActions.UnionWith(scan.Actions);
                    importsOthers |= scan.Imports;
                }

                continue;
            }

            if (top == "tools" && segments.Length == 2 && installScripts.Contains(name))
            {
                hooks.Add(BuildHook.InstallScripts);
                continue;
            }

            if (top is "contentfiles" or "content" && sourceExtensions.Contains(extension))
            {
                hooks.Add(BuildHook.SourceFiles);
                continue;
            }

            if (nativeExtensions.Contains(extension) || IsNativeAsset(segments))
            {
                native = true;
                continue;
            }

            if (!managedExtensions.Contains(extension) || name.EndsWith(".resources.dll", StringComparison.Ordinal))
            {
                continue;
            }

            var surface = SurfaceOf(top, isTool);
            if (surface == Surface.Reference)
            {
                continue;
            }

            if (top == "analyzers")
            {
                hooks.Add(BuildHook.Analyzers);
            }

            using var buffer = await Buffer(reader, file, cancel);
            var assembly = AssemblyInspector.Inspect(file, buffer);
            if (assembly == null)
            {
                native = true;
                continue;
            }

            if (assembly.IsReference)
            {
                continue;
            }

            if (surface == Surface.Tools)
            {
                tools.Add(assembly);
            }
            else
            {
                runtime.Add(assembly);
            }
        }

        // Most files under buildTransitive only import the ones under build
        if (importsOthers)
        {
            transitiveHooks.UnionWith(hooks.Where(_ => _ == BuildHook.MsBuildTasks));
            transitiveActions.UnionWith(actions);
        }

        // What a consumer references is what should trace to source. A package with nothing to reference
        // (an analyzer, a set of build tasks) is judged on the code it ships instead.
        var traced = await AddSymbols(runtime.Count > 0 ? runtime : tools, reader, files, openSymbols, cancel);

        var repository = nuspec.GetRepositoryMetadata();
        var commit = NullIfEmpty(repository.Commit);
        var (authorSigner, repositorySigned, owners) = await ReadSignature(reader, cancel);

        return new()
        {
            Id = identity.Id,
            Version = identity.Version.ToNormalizedString(),
            License = LicenseOf(nuspec),
            Repository = NormalizeRepository(repository.Url),
            Commit = commit,
            PackageTypes = packageTypes,
            Dependencies = nuspec
                .GetDependencyGroups()
                .SelectMany(_ => _.Packages)
                .Select(_ => _.Id)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Owners = owners,
            AuthorSigner = authorSigner,
            RepositorySigned = repositorySigned,
            BuildHooks = hooks.ToList(),
            BuildActions = actions.ToList(),
            RuntimeCapabilities = Union(runtime),
            ToolCapabilities = Union(tools),
            NativeBinaries = native,
            Obfuscated = runtime.Concat(tools).Any(_ => _.Obfuscated),
            Source = Summarize(traced, commit),
            NuGet = new()
            {
                Requests = Requests(nuspec),
                TransitiveHooks = transitiveHooks.ToList(),
                TransitiveActions = transitiveActions.ToList()
            }
        };
    }

    static List<NuGetRequest> Requests(NuspecReader nuspec) =>
        nuspec
            .GetDependencyGroups()
            .SelectMany(_ => _.Packages)
            .Select(_ => new NuGetRequest(_.Id, _.VersionRange.ToNormalizedString(), Includes(_, "Build"), Includes(_, "BuildTransitive")))
            .Distinct()
            .OrderBy(_ => _.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(_ => _.Range, StringComparer.Ordinal)
            .ThenBy(_ => _.Build)
            .ThenBy(_ => _.BuildTransitive)
            .ToList();

    // Everything comes along unless something is said, and leaving out goes ahead of taking in
    static bool Includes(NuGet.Packaging.Core.PackageDependency dependency, string asset)
    {
        bool Names(IReadOnlyList<string> assets) =>
            assets.Any(_ => _.Equals(asset, StringComparison.OrdinalIgnoreCase) || _.Equals("All", StringComparison.OrdinalIgnoreCase));

        return (dependency.Include.Count == 0 || Names(dependency.Include)) && !Names(dependency.Exclude);
    }

    // NuGet hands a consuming project only what is under lib and runtimes, and copies content into it.
    // Anything else in the package is reachable only by the package's build files, by the compiler
    // (analyzers), or by the package's own code going to find it.
    static Surface SurfaceOf(string top, bool isTool) =>
        top switch
        {
            "ref" => Surface.Reference,
            "lib" or "runtimes" or "contentfiles" or "content" => Surface.Runtime,
            "tools" when isTool => Surface.Runtime,
            _ => Surface.Tools
        };

    static bool IsNativeAsset(string[] segments) =>
        segments.Length > 3 &&
        segments[0].Equals("runtimes", StringComparison.OrdinalIgnoreCase) &&
        segments[2].Equals("native", StringComparison.OrdinalIgnoreCase);

    static async Task<MemoryStream> Buffer(PackageArchiveReader reader, string file, Cancel cancel)
    {
        var buffer = new MemoryStream();
        await using var stream = reader.GetStream(file);
        await stream.CopyToAsync(buffer, cancel);
        buffer.Position = 0;
        return buffer;
    }

    static readonly string[] noticeTasks = ["Warning", "Error", "Message"];
    static readonly string[] inertProjectAttributes = ["InitialTargets", "DefaultTargets", "ToolsVersion", "xmlns"];
    static readonly string[] inertTargetAttributes = ["Name", "Condition", "BeforeTargets", "AfterTargets"];

    /// <param name="Inert">
    /// True when the file can do nothing but put a warning, an error or a message in the build log, which
    /// is what the targets that tell a project its framework is unsupported do.
    /// </param>
    /// <param name="Imports">Whether it takes in other files.</param>
    /// <param name="Hooks">What there is to it beyond being an MSBuild file.</param>
    /// <param name="Actions">What it does beyond setting properties and items.</param>
    record BuildFileScan(bool Inert, bool Imports, IReadOnlyCollection<string> Hooks, IReadOnlyCollection<string> Actions);

    static BuildFileScan ScanBuildFile(Stream stream)
    {
        XDocument document;
        try
        {
            document = XDocument.Load(stream);
        }
        catch (System.Xml.XmlException)
        {
            // What cannot be read cannot be called inert
            return new(false, true, [], []);
        }

        var hooks = new HashSet<string>(StringComparer.Ordinal);
        var actions = new HashSet<string>(StringComparer.Ordinal);
        ScanBuildActions(document, hooks, actions);
        var inert = document.Root is
                    {
                        Name.LocalName: "Project"
                    } root &&
                    root.Attributes()
                        .All(_ => inertProjectAttributes.Contains(_.Name.LocalName)) &&
                    root.Elements().All(IsNoticeTarget);
        return new(inert, document.Descendants().Any(_ => _.Name.LocalName == "Import"), hooks, actions);
    }

    static bool IsNoticeTarget(XElement element) =>
        element.Name.LocalName == "Target" &&
        element.Attributes().All(_ => inertTargetAttributes.Contains(_.Name.LocalName)) &&
        element.Elements().All(task => noticeTasks.Contains(task.Name.LocalName) && !task.HasElements);

    static void ScanBuildActions(XDocument document, HashSet<string> hooks, HashSet<string> actions)
    {
        foreach (var element in document.Descendants())
        {
            switch (element.Name.LocalName)
            {
                case "Exec":
                    actions.Add(BuildAction.RunsCommands);
                    break;
                case "DownloadFile":
                    actions.Add(BuildAction.DownloadsFiles);
                    break;
                case "UsingTask":
                    hooks.Add(BuildHook.MsBuildTasks);
                    var factory = element.Attribute("TaskFactory")?.Value;
                    if (factory != null && factory.Contains("CodeTaskFactory", StringComparison.OrdinalIgnoreCase))
                    {
                        actions.Add(BuildAction.InlineCode);
                    }

                    break;
            }
        }
    }

    static async Task<IReadOnlyList<AssemblyFacts>> AddSymbols(
        List<AssemblyFacts> assemblies,
        PackageArchiveReader reader,
        List<string> files,
        Func<Task<Stream?>>? openSymbols,
        Cancel cancel)
    {
        var result = new List<AssemblyFacts>();
        foreach (var assembly in assemblies)
        {
            var symbolsPath = Path.ChangeExtension(assembly.Path, ".pdb");
            var inPackage = files.FirstOrDefault(_ => _.Equals(symbolsPath, StringComparison.OrdinalIgnoreCase));
            if (assembly.HasSymbols || inPackage == null)
            {
                result.Add(assembly);
                continue;
            }

            using var buffer = await Buffer(reader, inPackage, cancel);
            result.Add(WithSymbols(assembly, buffer));
        }

        if (openSymbols == null || result.All(_ => _.HasSymbols))
        {
            return result;
        }

        await using var symbols = await openSymbols();
        if (symbols == null)
        {
            return result;
        }

        using var archive = new ZipArchive(symbols, ZipArchiveMode.Read, true);
        for (var index = 0; index < result.Count; index++)
        {
            var assembly = result[index];
            if (assembly.HasSymbols)
            {
                continue;
            }

            var symbolsPath = Path.ChangeExtension(assembly.Path, ".pdb");
            var entry = archive.Entries.FirstOrDefault(_ => _.FullName.Replace('\\', '/').Equals(symbolsPath, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
            {
                continue;
            }

            using var buffer = new MemoryStream();
            await using (var stream = await entry.OpenAsync(cancel))
            {
                await stream.CopyToAsync(buffer, cancel);
            }

            buffer.Position = 0;
            result[index] = WithSymbols(assembly, buffer);
        }

        return result;
    }

    // A PDB that is present but is not a portable PDB still counts as symbols, with no Source Link to read
    static AssemblyFacts WithSymbols(AssemblyFacts assembly, Stream symbols) =>
        assembly with
        {
            HasSymbols = true,
            SourceLinks = AssemblyInspector.ReadSourceLinks(symbols) ?? []
        };

    static SourceEvidence Summarize(IReadOnlyList<AssemblyFacts> assemblies, string? commit)
    {
        var linked = assemblies.Where(_ => _.SourceLinks.Count > 0).ToList();
        return new()
        {
            Assemblies = assemblies.Count,
            WithSymbols = assemblies.Count(_ => _.HasSymbols),
            SourceLinked = linked.Count,
            Deterministic = assemblies.Count(_ => _.Deterministic),
            MatchingCommit = commit == null
                ? 0
                : linked.Count(_ => _.SourceLinks.Any(link => link.Contains(commit, StringComparison.OrdinalIgnoreCase))),
            SourceLinkRepository = linked
                .SelectMany(_ => _.SourceLinks)
                .Select(RepositoryOf)
                .FirstOrDefault(_ => _ != null)
        };
    }

    static string? RepositoryOf(string sourceLink)
    {
        if (!Uri.TryCreate(sourceLink.Replace("*", ""), UriKind.Absolute, out var uri))
        {
            return null;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) && segments.Length >= 2)
        {
            return $"https://github.com/{segments[0]}/{segments[1]}";
        }

        return $"{uri.Scheme}://{uri.Host}";
    }

    static List<Capability> Union(List<AssemblyFacts> assemblies) =>
        assemblies
            .SelectMany(_ => _.Capabilities)
            .Distinct()
            .Order()
            .ToList();

    static string? LicenseOf(NuspecReader nuspec)
    {
        var metadata = nuspec.GetLicenseMetadata();
        if (metadata != null)
        {
            return metadata.Type == LicenseType.Expression ? metadata.License : "license file in the package";
        }

        return NullIfEmpty(nuspec.GetLicenseUrl());
    }

    static async Task<(string? AuthorSigner, bool RepositorySigned, IReadOnlyList<string> Owners)> ReadSignature(PackageArchiveReader reader, Cancel cancel)
    {
        var signature = await reader.GetPrimarySignatureAsync(cancel);
        if (signature == null)
        {
            return (null, false, []);
        }

        var authorSigner = signature.Type == SignatureType.Author
            ? signature.SignerInfo.Certificate?.GetNameInfo(X509NameType.SimpleName, false)
            : null;

        var repositorySignature = signature as IRepositorySignature ?? RepositoryCountersignature.GetRepositoryCountersignature(signature);
        if (repositorySignature == null)
        {
            return (authorSigner, false, []);
        }

        IReadOnlyList<string> owners = repositorySignature.PackageOwners == null
            ? []
            : repositorySignature.PackageOwners.Order(StringComparer.OrdinalIgnoreCase).ToList();
        return (authorSigner, true, owners);
    }

    static string? NormalizeRepository(string? url) =>
        RepositoryUrl.Normalize(url);

    static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
