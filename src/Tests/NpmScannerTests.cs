public class NpmScannerTests
{
    static string Describe(RepositoryPackages found) =>
        string.Join(
            "\n",
            found
                .Packages
                .Select(_ => $"{_.Id} {_.Version}{(_.Transitive ? " (transitive)" : "")}{(_.Source == null ? "" : $" from {_.Source}")}{(_.Hash == null ? "" : $", {_.Hash}")}")
                .Concat(found.Notes.Select(_ => $"note: {_}")));

    static Task Scan(TempDirectory directory) =>
        Verify(
            new
            {
                asked = Describe(RepositoryScanner.Scan(directory.Path)),
                transitive = Describe(RepositoryScanner.Scan(directory.Path, true))
            });

    // What the root asks for in every one of these, so that the lock files can be told apart
    const string root =
        """
        {
          "name": "root",
          "private": true,
          "workspaces": ["packages/*"],
          "dependencies": {
            "widget": "^1.0.0",
            "alias": "npm:gadget@^2.0.0",
            "@acme/local": "*",
            "from-git": "github:acme/from-git#main"
          },
          "devDependencies": { "@acme/tool": "~3.1.0" }
        }
        """;

    const string local =
        """
        {
          "name": "@acme/local",
          "version": "1.0.0",
          "dependencies": { "widget": "^0.9.0" },
          "peerDependencies": { "react": ">=17" }
        }
        """;

    static TempDirectory Workspace(string lockFile, string content)
    {
        var directory = new TempDirectory();
        directory.Write("package.json", root);
        directory.Write("packages/local/package.json", local);
        directory.Write(lockFile, content);
        return directory;
    }

    [Test]
    public async Task PackageLock()
    {
        using var directory = Workspace(
            "package-lock.json",
            """
            {
              "name": "root",
              "lockfileVersion": 3,
              "packages": {
                "": { "name": "root" },
                "packages/local": { "name": "@acme/local", "version": "1.0.0" },
                "packages/local/node_modules/widget": { "version": "0.9.4", "resolved": "https://registry.npmjs.org/widget/-/widget-0.9.4.tgz" },
                "node_modules/@acme/local": { "resolved": "packages/local", "link": true },
                "node_modules/@acme/tool": { "version": "3.1.7", "resolved": "https://registry.npmjs.org/@acme/tool/-/tool-3.1.7.tgz", "dev": true },
                "node_modules/alias": { "name": "gadget", "version": "2.3.0", "resolved": "https://registry.npmjs.org/gadget/-/gadget-2.3.0.tgz" },
                "node_modules/from-git": { "version": "4.0.0", "resolved": "git+ssh://git@github.com/acme/from-git.git#0123456789abcdef0123456789abcdef01234567" },
                "node_modules/react": { "version": "19.0.0", "resolved": "https://registry.npmjs.org/react/-/react-19.0.0.tgz", "peer": true },
                "node_modules/widget": { "version": "1.4.2", "resolved": "https://registry.npmjs.org/widget/-/widget-1.4.2.tgz" },
                "node_modules/widget/node_modules/bundled": { "version": "1.0.0", "inBundle": true },
                "node_modules/deep": { "version": "0.1.0", "resolved": "https://registry.npmjs.org/deep/-/deep-0.1.0.tgz" }
              }
            }
            """);
        await Scan(directory);
    }

    // A repository can publish its dependencies inside its own package. They are marked the same as what
    // comes inside the file of a dependency, and unlike those are fetched from npm.
    [Test]
    public async Task BundledByTheRepository()
    {
        using var directory = new TempDirectory();
        directory.Write("package.json", """{ "dependencies": { "widget": "^1.0.0", "gadget": "^2.0.0" }, "bundleDependencies": ["widget", "gadget"] }""");
        directory.Write(
            "package-lock.json",
            """
            {
              "lockfileVersion": 3,
              "packages": {
                "": {},
                "node_modules/widget": { "version": "1.4.2", "resolved": "https://registry.npmjs.org/widget/-/widget-1.4.2.tgz", "inBundle": true },
                "node_modules/gadget": { "version": "2.3.0", "inBundle": true },
                "node_modules/gadget/node_modules/deep": { "version": "0.1.0", "resolved": "https://registry.npmjs.org/deep/-/deep-0.1.0.tgz", "inBundle": true },
                "node_modules/gadget/node_modules/inside-gadget": { "version": "1.0.0", "inBundle": true }
              }
            }
            """);
        await Scan(directory);
    }

    // Written by npm 6 and before, and by nothing for a workspace
    [Test]
    public async Task OldPackageLock()
    {
        using var directory = new TempDirectory();
        directory.Write("package.json", root);
        directory.Write(
            "package-lock.json",
            """
            {
              "lockfileVersion": 1,
              "dependencies": {
                "@acme/local": { "version": "file:packages/local" },
                "@acme/tool": { "version": "3.1.7", "resolved": "https://registry.npmjs.org/@acme/tool/-/tool-3.1.7.tgz", "dev": true },
                "alias": { "version": "npm:gadget@2.3.0", "resolved": "https://registry.npmjs.org/gadget/-/gadget-2.3.0.tgz" },
                "from-git": { "version": "github:acme/from-git#0123456789abcdef0123456789abcdef01234567", "from": "github:acme/from-git#main" },
                "widget": {
                  "version": "1.4.2",
                  "resolved": "https://registry.npmjs.org/widget/-/widget-1.4.2.tgz",
                  "dependencies": {
                    "bundled": { "version": "1.0.0", "bundled": true },
                    "deep": { "version": "0.1.0", "resolved": "https://registry.npmjs.org/deep/-/deep-0.1.0.tgz" }
                  }
                }
              }
            }
            """);
        await Scan(directory);
    }

    [Test]
    public async Task Bun()
    {
        using var directory = Workspace(
            "bun.lock",
            """
            {
              "lockfileVersion": 1,
              "workspaces": {
                "": { "name": "root", "dependencies": { "widget": "^1.0.0", }, },
                "packages/local": { "name": "@acme/local", "version": "1.0.0", },
              },
              "packages": {
                "@acme/local": ["@acme/local@workspace:packages/local"],
                "@acme/local/widget": ["widget@0.9.4", "", {}, "sha512-bG9jYWw="],
                "@acme/tool": ["@acme/tool@3.1.7", "", { "bin": "cli.js" }, "sha512-dG9vbA=="],
                "alias": ["gadget@2.3.0", "", {}, "sha512-Z2FkZ2V0"],
                "deep": ["deep@0.1.0", "", {}, "sha512-ZGVlcA=="],
                "from-git": ["from-git@github:acme/from-git#0123456", {}, "acme-from-git-0123456"],
                "react": ["react@19.0.0", "", {}, "sha512-cmVhY3Q="],
                "widget": ["widget@1.4.2", "", { "dependencies": { "deep": "^0.1.0" } }, "sha512-d2lkZ2V0"],
              }
            }
            """);
        await Scan(directory);
    }

    [Test]
    public async Task Pnpm()
    {
        using var directory = Workspace(
            "pnpm-lock.yaml",
            """
            lockfileVersion: '9.0'

            importers:

              .:
                dependencies:
                  '@acme/local':
                    specifier: '*'
                    version: link:packages/local
                  alias:
                    specifier: npm:gadget@^2.0.0
                    version: gadget@2.3.0(react@19.0.0)
                  from-git:
                    specifier: github:acme/from-git#main
                    version: https://codeload.github.com/acme/from-git/tar.gz/0123456789abcdef0123456789abcdef01234567
                  widget:
                    specifier: ^1.0.0
                    version: 1.4.2(react@19.0.0)
                devDependencies:
                  '@acme/tool':
                    specifier: ~3.1.0
                    version: 3.1.7

              packages/local:
                dependencies:
                  widget:
                    specifier: ^0.9.0
                    version: 0.9.4

            packages:

              '@acme/tool@3.1.7':
                resolution: {integrity: sha512-dG9vbA==}

              deep@0.1.0:
                resolution: {integrity: sha512-ZGVlcA==}

              from-git@https://codeload.github.com/acme/from-git/tar.gz/0123456789abcdef0123456789abcdef01234567:
                resolution: {tarball: https://codeload.github.com/acme/from-git/tar.gz/0123456789abcdef0123456789abcdef01234567}
                version: 4.0.0

              gadget@2.3.0:
                resolution: {integrity: sha512-Z2FkZ2V0}

              widget@0.9.4:
                resolution: {integrity: sha512-bG9jYWw=}

              widget@1.4.2:
                resolution: {integrity: sha512-d2lkZ2V0}

            snapshots:

              widget@1.4.2(react@19.0.0): {}
            """);
        await Scan(directory);
    }

    // The two spellings that came before, the older of them for a repository with one project
    [Test]
    public async Task OldPnpm()
    {
        using var six = Workspace(
            "pnpm-lock.yaml",
            """
            lockfileVersion: '6.0'
            importers:
              .:
                dependencies:
                  alias:
                    specifier: npm:gadget@^2.0.0
                    version: /gadget@2.3.0
                  widget:
                    specifier: ^1.0.0
                    version: 1.4.2(react@19.0.0)
              packages/local: {}
            packages:
              /gadget@2.3.0:
                resolution: {integrity: sha512-Z2FkZ2V0}
              /widget@1.4.2(react@19.0.0):
                resolution: {integrity: sha512-d2lkZ2V0}
            """);
        using var five = new TempDirectory();
        five.Write("package.json", """{ "dependencies": { "@acme/tool": "^3", "alias": "npm:gadget@^2.0.0", "from-git": "acme/from-git", "widget": "^1.0.0" } }""");
        five.Write(
            "pnpm-lock.yaml",
            """
            lockfileVersion: 5.4
            specifiers:
              '@acme/tool': ^3
            dependencies:
              '@acme/tool': 3.1.7_react@19.0.0
              alias: /gadget/2.3.0
              from-git: github.com/acme/from-git/0123456789abcdef0123456789abcdef01234567
              widget: 1.4.2
            packages:
              /@acme/tool/3.1.7_react@19.0.0:
                resolution: {integrity: sha512-dG9vbA==}
              /gadget/2.3.0:
                resolution: {integrity: sha512-Z2FkZ2V0}
              /widget/1.4.2:
                resolution: {integrity: sha512-d2lkZ2V0}
              github.com/acme/from-git/0123456789abcdef0123456789abcdef01234567:
                resolution: {tarball: https://codeload.github.com/acme/from-git/tar.gz/0123456789abcdef0123456789abcdef01234567}
                name: from-git
                version: 4.0.0
            """);
        await Verify(
            new
            {
                six = Describe(RepositoryScanner.Scan(six.Path, true)),
                five = Describe(RepositoryScanner.Scan(five.Path, true))
            });
    }

    [Test]
    public async Task YarnClassic()
    {
        using var directory = Workspace(
            "yarn.lock",
            """
            # THIS IS AN AUTOGENERATED FILE. DO NOT EDIT THIS FILE DIRECTLY.
            # yarn lockfile v1


            "@acme/tool@~3.1.0":
              version "3.1.7"
              resolved "https://registry.yarnpkg.com/@acme/tool/-/tool-3.1.7.tgz#0123456789abcdef0123456789abcdef01234567"
              integrity sha512-dG9vbA==

            "alias@npm:gadget@^2.0.0":
              version "2.3.0"
              resolved "https://registry.yarnpkg.com/gadget/-/gadget-2.3.0.tgz#0123456789abcdef0123456789abcdef01234567"

            deep@^0.1.0, deep@^0.1.1:
              version "0.1.0"
              resolved "https://registry.yarnpkg.com/deep/-/deep-0.1.0.tgz#0123456789abcdef0123456789abcdef01234567"

            "from-git@github:acme/from-git#main":
              version "4.0.0"
              resolved "https://codeload.github.com/acme/from-git/tar.gz/0123456789abcdef0123456789abcdef01234567"

            widget@^0.9.0:
              version "0.9.4"
              resolved "https://registry.yarnpkg.com/widget/-/widget-0.9.4.tgz#0123456789abcdef0123456789abcdef01234567"

            widget@^1.0.0:
              version "1.4.2"
              resolved "https://registry.yarnpkg.com/widget/-/widget-1.4.2.tgz#0123456789abcdef0123456789abcdef01234567"
              dependencies:
                deep "^0.1.0"
            """);
        await Scan(directory);
    }

    [Test]
    public async Task YarnBerry()
    {
        using var directory = Workspace(
            "yarn.lock",
            """
            # This file is generated by running "yarn install" inside your project.

            __metadata:
              version: 8
              cacheKey: 10c0

            "@acme/local@npm:*, @acme/local@workspace:packages/local":
              version: 0.0.0-use.local
              resolution: "@acme/local@workspace:packages/local"
              languageName: unknown
              linkType: soft

            "@acme/tool@patch:@acme/tool@npm%3A~3.1.0#~/.yarn/patches/tool.patch":
              version: 3.1.7
              resolution: "@acme/tool@patch:@acme/tool@npm%3A3.1.7#~/.yarn/patches/tool.patch::version=3.1.7&hash=abc"
              linkType: hard

            "alias@npm:gadget@^2.0.0":
              version: 2.3.0
              resolution: "gadget@npm:2.3.0"
              linkType: hard

            "deep@npm:^0.1.0":
              version: 0.1.0
              resolution: "deep@npm:0.1.0"
              linkType: hard

            "from-git@github:acme/from-git#main":
              version: 4.0.0
              resolution: "from-git@https://github.com/acme/from-git.git#commit=0123456789abcdef0123456789abcdef01234567"
              linkType: hard

            "root@workspace:.":
              version: 0.0.0-use.local
              resolution: "root@workspace:."
              linkType: soft

            "widget@npm:^0.9.0":
              version: 0.9.4
              resolution: "widget@npm:0.9.4"
              linkType: hard

            "widget@npm:^1.0.0":
              version: 1.4.2
              resolution: "widget@npm:1.4.2"
              linkType: hard
            """);
        await Scan(directory);
    }

    // The range is in the settings of Yarn, and there is more than one version it could be
    [Test]
    public async Task YarnCatalogs()
    {
        using var directory = new TempDirectory();
        directory.Write("package.json", """{ "dependencies": { "widget": "catalog:", "gadget": "catalog:old", "sprocket": "catalog:" } }""");
        directory.Write(
            ".yarnrc.yml",
            """
            catalog:
              widget: ^1.0.0
              gadget: ^2.0.0
            catalogs:
              old:
                gadget: ^1.0.0
            """);
        directory.Write(
            "yarn.lock",
            """
            __metadata:
              version: 8

            "gadget@npm:^1.0.0":
              version: 1.9.0
              resolution: "gadget@npm:1.9.0"

            "gadget@npm:^2.0.0":
              version: 2.3.0
              resolution: "gadget@npm:2.3.0"

            "root@workspace:.":
              version: 0.0.0-use.local
              resolution: "root@workspace:."

            "widget@npm:^0.9.0":
              version: 0.9.4
              resolution: "widget@npm:0.9.4"

            "widget@npm:^1.0.0":
              version: 1.4.2
              resolution: "widget@npm:1.4.2"
            """);
        await Scan(directory);
    }

    // What a range comes to depends on the day it is asked, so nothing is made up for it
    [Test]
    public async Task NoLockFile()
    {
        using var directory = Workspace("readme.md", "");
        directory.Write("samples/pinned/package.json", """{ "dependencies": { "widget": "1.4.2" }, "peerDependencies": { "react": "19.0.0" } }""");
        directory.Write("samples/many/package.json", """{ "dependencies": { "a": "1", "b": "1", "c": "1", "d": "1", "e": "1", "f": "1", "g": "1" } }""");
        await Scan(directory);
    }

    // A registry that stands in front of npm, as many companies have, and one with packages of its own
    [Test]
    public async Task OtherRegistries()
    {
        using var directory = new TempDirectory();
        directory.Write("package.json", """{ "dependencies": { "widget": "^1.0.0", "@corp/secret": "^1.0.0" } }""");
        directory.Write(
            "package-lock.json",
            """
            {
              "lockfileVersion": 3,
              "packages": {
                "": {},
                "node_modules/widget": { "version": "1.4.2", "resolved": "https://user:secret@npm.example.com/widget/-/widget-1.4.2.tgz", "integrity": "sha512-d2lkZ2V0" },
                "node_modules/@corp/secret": { "version": "1.0.1", "resolved": "https://npm.example.com/@corp/secret/-/secret-1.0.1.tgz" }
              }
            }
            """);
        await Scan(directory);
    }

    [Test]
    public async Task LockFilesThatAreNoUse()
    {
        const string packageJson = """{ "dependencies": { "widget": "^1.0.0" } }""";
        using var directory = new TempDirectory();
        directory.Write("binary/package.json", packageJson);
        directory.Write("binary/bun.lockb", "#!/usr/bin/env bun\n\0");
        directory.Write("conflict/package.json", packageJson);
        directory.Write("conflict/package-lock.json", "<<<<<<< HEAD\n{}\n=======\n");
        directory.Write("conflict-pnpm/package.json", packageJson);
        directory.Write("conflict-pnpm/pnpm-lock.yaml", "lockfileVersion: '9.0'\n<<<<<<< HEAD\n  a: b: c\n=======\n");
        directory.Write("stale/package.json", """{ "dependencies": { "widget": "^1.0.0", "added-since": "^1.0.0" } }""");
        directory.Write("stale/package-lock.json", """{ "lockfileVersion": 3, "packages": { "": {}, "node_modules/widget": { "version": "1.4.2" } } }""");
        directory.Write("strange/package.json", """{ "dependencies": { "a\n## b": "1.0.0" } }""");
        directory.Write("template/package.json", "{ {{name}} }");
        await Scan(directory);
    }

    // npm uses the one that gets published over the other. Any others are used by whoever uses that tool.
    [Test]
    public async Task SeveralLockFiles()
    {
        using var directory = new TempDirectory();
        directory.Write("package.json", """{ "dependencies": { "widget": "^1.0.0" } }""");
        directory.Write("package-lock.json", """{ "lockfileVersion": 3, "packages": { "": {}, "node_modules/widget": { "version": "1.0.0" } } }""");
        directory.Write("npm-shrinkwrap.json", """{ "lockfileVersion": 3, "packages": { "": {}, "node_modules/widget": { "version": "1.1.0" } } }""");
        directory.Write("bun.lock", """{ "workspaces": { "": {} }, "packages": { "widget": ["widget@1.2.0", "", {}, "sha512-eA=="] } }""");
        // A project of its own, with nothing of the one above it
        directory.Write("example/package.json", """{ "dependencies": { "widget": "^1.0.0" } }""");
        directory.Write("example/package-lock.json", """{ "lockfileVersion": 3, "packages": { "": {}, "node_modules/widget": { "version": "1.3.0" } } }""");
        await Scan(directory);
    }

    // NuGet once unpacked packages into a folder of the same name that JavaScript repositories keep their own
    // projects in, and libraries copied into a web site bring what they were built with
    [Test]
    public async Task FoldersThatAreSomebodyElses()
    {
        using var directory = new TempDirectory();
        directory.Write("packages/mine/package.json", """{ "dependencies": { "widget": "1.0.0" } }""");
        directory.Write("packages/mine/Mine.csproj", """<Project><ItemGroup><PackageReference Include="NotLookedAt" Version="1.0.0" /></ItemGroup></Project>""");
        directory.Write("packages/jQuery.3.7.1/jQuery.3.7.1.nupkg", "");
        directory.Write("packages/jQuery.3.7.1/content/package.json", """{ "dependencies": { "theirs": "1.0.0" } }""");
        directory.Write("site/wwwroot/lib/jquery/package.json", """{ "devDependencies": { "theirs": "1.0.0" } }""");
        directory.Write("site/node_modules/theirs/package.json", """{ "dependencies": { "theirs": "1.0.0" } }""");
        directory.Write("site/bin/package.json", """{ "dependencies": { "theirs": "1.0.0" } }""");
        await Scan(directory);
    }
}
