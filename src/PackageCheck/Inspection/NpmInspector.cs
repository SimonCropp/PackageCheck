namespace PackageCheck;

/// <summary>
/// Reads an npm package file and reports what is in it. Nothing in it is run.
/// </summary>
static class NpmInspector
{
    static readonly JsonDocumentOptions options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <param name="package">The package file.</param>
    /// <param name="manifest">What npm says about the version.</param>
    /// <param name="provenance">The statement of what it was built from.</param>
    /// <param name="cancel">Stops the read.</param>
    public static async Task<PackageFacts> Inspect(Stream package, NpmManifest manifest, NpmProvenance? provenance, Cancel cancel)
    {
        var archive = await NpmArchive.Read(package, cancel);
        using var document = ReadPackageJson(archive);
        var root = document.RootElement;

        // npm takes the publisher's word for what a package.json says and does not compare it with the one
        // in the file. It installs the dependencies in its own copy, and runs the scripts in the file. What
        // either one says is counted.
        var dependencies = manifest.Dependencies.With(NpmDependencies.Read(root));
        var hooks = new SortedSet<string>(StringComparer.Ordinal);
        var command = new InstallCommand();
        var scripts = Json.Object(root, "scripts");
        foreach (var (name, line) in NpmDocument.ReadInstallScripts(root).Concat(manifest.Scripts).Distinct())
        {
            hooks.Add(HookFor(name, line));
            command.Read(line, _ => scripts is { } listed ? Json.Text(listed, _) : null);
        }

        // What npm does with a binding.gyp when nothing else is said about installing
        if (archive.HasNativeBuild &&
            !hooks.Contains(BuildHook.PreInstall) &&
            !hooks.Contains(BuildHook.Install) &&
            !(root.TryGetProperty("gypfile", out var gyp) && gyp.ValueKind == JsonValueKind.False))
        {
            hooks.Add(BuildHook.NativeBuild);
        }

        var scanner = new JavaScriptScanner(archive.Files, root);
        var runtime = scanner.Follow(scanner.EntryPoints());
        var install = scanner.Follow(command.Files, command.Code);
        return new()
        {
            Id = manifest.Id,
            Version = manifest.Version,
            License = manifest.License,
            Repository = manifest.Repository,
            // What the build service signed says where the version came from. The other is what the
            // publisher's own machine had checked out.
            Commit = provenance?.Commit ?? manifest.Commit,
            Dependencies = dependencies.Packages,
            Owners = manifest.Owners,
            BuildHooks = hooks.ToList(),
            BuildActions = command.Actions.ToList(),
            RuntimeCapabilities = runtime.Capabilities.Order().ToList(),
            ToolCapabilities = install.Capabilities.Order().ToList(),
            NativeBinaries = archive.Native,
            Obfuscated = runtime.Obfuscated || install.Obfuscated,
            Npm = new()
            {
                TrustedPublisher = manifest.TrustedPublisher,
                Publisher = manifest.Publisher,
                Provenance = provenance,
                ProvenanceMissing = manifest.HasProvenance && provenance == null,
                OutsideDependencies = dependencies.Outside,
                Ranges = dependencies.Ranges,
                UnreadCode = runtime.Unread || install.Unread
            }
        };
    }

    static string HookFor(string script, string line) =>
        script switch
        {
            // npm writes this into its own copy for a package that has a binding.gyp and no such script
            "install" when line.Trim() == "node-gyp rebuild" => BuildHook.NativeBuild,
            "preinstall" => BuildHook.PreInstall,
            "install" => BuildHook.Install,
            _ => BuildHook.PostInstall
        };

    static JsonDocument ReadPackageJson(NpmArchive archive)
    {
        if (archive.Files.GetValueOrDefault("package.json") is { } text)
        {
            try
            {
                var document = JsonDocument.Parse(text, options);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    return document;
                }

                document.Dispose();
            }
            catch (JsonException)
            {
                // npm cannot read it either, and goes by its own copy
            }
        }

        return JsonDocument.Parse("{}");
    }
}
