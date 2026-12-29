public class NpmInspectorTests
{
    const string packageJson =
        """
        {
          "name": "acme-widget",
          "version": "1.0.0",
          "main": "lib/index.js",
          "scripts": {
            "postinstall": "node scripts/install.js",
            "test": "curl https://example.com"
          },
          "dependencies": {
            "gadget": "^1.0.0",
            "from-git": "github:acme/from-git#0123456",
            "renamed": "npm:sprocket@^2.0.0"
          },
          "optionalDependencies": { "acme-widget-win32": "1.0.0" },
          "peerDependencies": { "react": "*", "vue": "*" },
          "peerDependenciesMeta": { "vue": { "optional": true } },
          "devDependencies": { "only-for-its-authors": "1.0.0" }
        }
        """;

    [Test]
    public async Task WhatIsRead() =>
        await Verify(
            await NpmFactory.Inspect(
                packageJson,
                ("lib/index.js", "const fs = require('fs'); fs.readFileSync('x');"),
                ("scripts/install.js", "fetch('https://example.com').then(run); require('child_process').exec('x');"),
                ("test/index.js", "eval(process.env.SECRET);")));

    // npm does not compare the two copies of a package.json it has, so one can say less than the other
    [Test]
    public async Task EitherCopyOfThePackageJson()
    {
        using var stream = new MemoryStream(
            NpmFactory.Create(
                """{ "scripts": { "preinstall": "node hidden.js" }, "dependencies": { "gadget": "^1.0.0" } }""",
                ("hidden.js", "require('https');")));
        var manifest = new NpmManifest("acme-widget", "1.0.0")
        {
            Scripts = new Dictionary<string, string>
            {
                ["postinstall"] = "wget https://example.com/x"
            },
            Dependencies = new(
                new Dictionary<string, string>
                {
                    ["gadget"] = "^2.0.0",
                    ["sprocket"] = "*"
                },
                [])
        };

        var facts = await NpmInspector.Inspect(stream, manifest, null, default);

        await Verify(
            new
            {
                facts.BuildHooks,
                facts.BuildActions,
                facts.ToolCapabilities,
                facts.Dependencies,
                facts.Npm!.Ranges
            });
    }

    // npm builds a package that has a binding.gyp, without being told to
    [Test]
    public async Task NativeCode()
    {
        static async Task<string> Hooks(string json, params (string, string)[] files)
        {
            var facts = await NpmFactory.Inspect(json, files);
            return $"{string.Join(", ", facts.BuildHooks)}|{facts.NativeBinaries}";
        }

        await Assert.That(await Hooks("{}", ("binding.gyp", "{}"))).IsEqualTo("native build|False");
        await Assert.That(await Hooks("""{ "gypfile": false }""", ("binding.gyp", "{}"))).IsEqualTo("|False");
        await Assert.That(await Hooks("""{ "scripts": { "install": "node build.js" } }""", ("binding.gyp", "{}"))).IsEqualTo("install script|False");
        await Assert.That(await Hooks("""{ "scripts": { "install": "node-gyp rebuild" } }""", ("binding.gyp", "{}"))).IsEqualTo("native build|False");
        await Assert.That(await Hooks("{}", ("deps/binding.gyp", "{}"))).IsEqualTo("|False");
        await Assert.That(await Hooks("{}", ("prebuilds/widget.node", "x"))).IsEqualTo("|True");
        await Assert.That(await Hooks("{}", ("bin/widget", "MZ\0\0"))).IsEqualTo("|True");
        await Assert.That(await Hooks("{}", ("bin/widget", "\u007fELF\0"))).IsEqualTo("|True");
        await Assert.That(await Hooks("{}", ("LICENSE", "MIT"))).IsEqualTo("|False");
    }

    [Test]
    public async Task CodeThatCannotBeRead()
    {
        var facts = await NpmFactory.Inspect("{}", ("index.js", "this is not JavaScript"));
        await Assert.That(facts.Npm!.UnreadCode).IsTrue();

        // What nothing leads to is not looked at, so it does not matter that it cannot be read
        var other = await NpmFactory.Inspect("{}", ("index.js", "var x;"), ("template.js", "{{ not }} JavaScript"));
        await Assert.That(other.Npm!.UnreadCode).IsFalse();
    }

    [Test]
    public async Task WithoutAPackageJson()
    {
        var none = await NpmFactory.Inspect(null, ("index.js", "require('fs');"));
        var damaged = await NpmFactory.Inspect("{ not json", ("index.js", "require('fs');"));

        await Assert.That(string.Join(", ", none.RuntimeCapabilities)).IsEqualTo("FileSystem");
        await Assert.That(string.Join(", ", damaged.RuntimeCapabilities)).IsEqualTo("FileSystem");
    }

    // An archive is meant to end with empty blocks, and npm unpacks one that does not
    [Test]
    public async Task ArchiveWithoutAnEnd()
    {
        using var packed = new MemoryStream(NpmFactory.Create("{}", ("index.js", "require('fs');")));
        await using var unpacked = new GZipStream(packed, CompressionMode.Decompress);
        using var content = new MemoryStream();
        await unpacked.CopyToAsync(content);
        using var package = new MemoryStream();
        await using (var compressed = new GZipStream(package, CompressionLevel.Fastest, true))
        {
            await compressed.WriteAsync(content.GetBuffer().AsMemory(0, (int) content.Length - 1024));
        }

        package.Position = 0;
        var facts = await NpmInspector.Inspect(package, new("acme-widget", "1.0.0"), null, default);

        await Assert.That(string.Join(", ", facts.RuntimeCapabilities)).IsEqualTo("FileSystem");
    }

    // A path that leads out of the package is one that nothing legitimate has
    [Test]
    public async Task PathsThatLeadOut()
    {
        var facts = await NpmFactory.Inspect("{}", ("../../index.js", "require('fs');"), ("./index.js", "require('https');"));
        await Assert.That(string.Join(", ", facts.RuntimeCapabilities)).IsEqualTo("Network");
    }
}
