using System.Text.Json;

public class JavaScriptScannerTests
{
    static string Capabilities(string text, bool isModule = false)
    {
        var file = JavaScriptFile.Read(text, isModule);
        return string.Join(", ", file.Capabilities.Order());
    }

    [Test]
    // Modules built into Node, however they are asked for
    [Arguments("const http = require('http');", "Network")]
    [Arguments("import { spawn } from 'node:child_process';", "Processes")]
    [Arguments("import('fs/promises').then(use);", "FileSystem")]
    [Arguments("export * from 'fs';", "FileSystem")]
    [Arguments("import { createRequire } from 'module'; const r = createRequire(import.meta.url); r('./x');", "")]
    [Arguments("import { createRequire } from 'module'; const require = createRequire(import.meta.url); require(name);", "AssemblyLoading")]
    [Arguments("var x = __require('child_process');", "Processes")]
    [Arguments("var x = o('child_process');", "Processes")]
    [Arguments("process.getBuiltinModule('fs');", "FileSystem")]
    [Arguments("require('child_' + 'process');", "Processes")]
    [Arguments("require(`fs`);", "FileSystem")]
    [Arguments("require('lodash'); require('./http');", "")]
    // Lists of names, which say nothing about using the network
    [Arguments("const { METHODS, STATUS_CODES: codes } = require('node:http');", "")]
    [Arguments("const text = require('http').STATUS_CODES[404];", "")]
    [Arguments("import { METHODS } from 'node:http';", "")]
    [Arguments("const { METHODS, request } = require('node:http');", "Network")]
    [Arguments("import http, { METHODS } from 'node:http';", "Network")]
    [Arguments("import 'node:http';", "Network")]
    // A name that is not written out
    [Arguments("require(name);", "AssemblyLoading")]
    [Arguments("import(name);", "AssemblyLoading")]
    [Arguments("module.require(name);", "AssemblyLoading")]
    [Arguments("require(__dirname + '/lib');", "")]
    [Arguments("require(path.join(__dirname, 'lib', 'x'));", "")]
    [Arguments("function f(require) { require(name); }", "")]
    // What a host offers everywhere
    [Arguments("fetch('https://example.com');", "Network")]
    [Arguments("globalThis.fetch(url);", "Network")]
    [Arguments("new WebSocket(url);", "Network")]
    [Arguments("navigator.sendBeacon(url);", "Network")]
    [Arguments("function fetch() {} fetch();", "")]
    [Arguments("function f(fetch) { fetch(); }", "")]
    [Arguments("import { fetch } from './mine.js'; fetch();", "")]
    [Arguments("{ let fetch = 1; } fetch();", "Network")]
    [Arguments("cache.fetch(key);", "")]
    [Arguments("const x = { fetch: 1 };", "")]
    [Arguments("if (typeof fetch === 'undefined') {}", "")]
    // Code made out of text
    [Arguments("eval(text);", "CodeGeneration")]
    [Arguments("new Function('a', 'return a');", "CodeGeneration")]
    [Arguments("Function('return this')();", "")]
    [Arguments("x instanceof Function;", "")]
    // Whether this is a production build is no secret
    [Arguments("process.env.NODE_ENV === 'production';", "")]
    [Arguments("process.env['NODE_ENV'];", "")]
    [Arguments("process.env.NPM_TOKEN;", "EnvironmentVariables")]
    [Arguments("send(process.env);", "EnvironmentVariables")]
    [Arguments("const { env } = process; env.HOME;", "EnvironmentVariables")]
    [Arguments("const { env: values } = globalThis.process;", "EnvironmentVariables")]
    [Arguments("const { platform } = process;", "")]
    [Arguments("require('process').env.HOME;", "EnvironmentVariables")]
    [Arguments("const { fetch: get } = globalThis;", "Network")]
    [Arguments("import { env } from 'node:process';", "EnvironmentVariables")]
    [Arguments("process.dlopen(module, file);", "NativeCalls")]
    [Arguments("require('./build/addon.node');", "NativeCalls")]
    // Neither a comment nor text is code
    [Arguments("// fetch(url)\nvar x = 'eval(text)';", "")]
    public async Task What(string text, string expected) =>
        await Assert.That(Capabilities(text)).IsEqualTo(expected);

    // The two kinds of file do not say which they are, and a package can be wrong about its own
    [Test]
    public async Task EitherKindOfFile()
    {
        await Assert.That(Capabilities("import fs from 'fs';")).IsEqualTo("FileSystem");
        await Assert.That(Capabilities("with (a) { require('fs'); }", true)).IsEqualTo("FileSystem");
        await Assert.That(JavaScriptFile.Read("const x: number = 1;", true).Unread).IsTrue();
    }

    // Generated code nests deeper than a stack goes
    [Test]
    public async Task DeepCode()
    {
        var deep = $"x = {string.Concat(Enumerable.Repeat("'a' + ", 20_000))}fetch(url);";
        await Assert.That(Capabilities(deep)).IsEqualTo("Network");
        var tooDeep = $"{new string('[', 200_000)}{new string(']', 200_000)}";
        await Assert.That(JavaScriptFile.Read(tooDeep, false).Unread).IsTrue();
    }

    [Test]
    public async Task Obfuscated()
    {
        var names = Enumerable
            .Range(0, 12)
            .Select(_ => $"_0x{0x1a2b + _:x}")
            .ToList();
        var obfuscated = JavaScriptFile.Read($"var {string.Join(", ", names)};", false);
        var ordinary = JavaScriptFile.Read("var _0x1a2b = 1, a, b;", false);

        await Assert.That(obfuscated.Obfuscated).IsTrue();
        await Assert.That(ordinary.Obfuscated).IsFalse();
    }

    static async Task<string> Runs(string packageJson, params (string Path, string Content)[] files)
    {
        using var document = JsonDocument.Parse(packageJson);
        var held = files.ToDictionary(_ => _.Path, string? (_) => _.Content, StringComparer.Ordinal);
        var scanner = new JavaScriptScanner(held, document.RootElement);
        var reach = scanner.Follow(scanner.EntryPoints());
        await Assert.That(reach.Unread).IsFalse();
        return string.Join(", ", reach.Capabilities.Order());
    }

    const string network = "require('https');";

    // Published along with the package, and started by nothing in it
    [Test]
    public async Task OnlyWhatIsReached() =>
        await Assert.That(
                await Runs(
                    """{ "main": "lib" }""",
                    ("lib/index.js", "require('./used');"),
                    ("lib/used.js", "require('fs');"),
                    ("lib/unused.js", network),
                    ("test/index.js", network)))
            .IsEqualTo("FileSystem");

    [Test]
    [Arguments("{}", "index.js")]
    [Arguments("""{ "main": "./lib/main" }""", "lib/main.js")]
    [Arguments("""{ "main": "lib" }""", "lib/index.js")]
    [Arguments("""{ "module": "esm.mjs" }""", "esm.mjs")]
    [Arguments("""{ "browser": { "./a.js": "./b.js", "fs": false } }""", "b.js")]
    [Arguments("""{ "bin": "cli" }""", "cli")]
    [Arguments("""{ "bin": { "widget": "bin/widget.js" } }""", "bin/widget.js")]
    [Arguments("""{ "exports": "./only.js" }""", "only.js")]
    [Arguments("""{ "exports": { ".": { "import": { "default": "./esm.js" } } } }""", "esm.js")]
    [Arguments("""{ "exports": { "./features/*": "./features/*.js" } }""", "features/one.js")]
    [Arguments("""{ "exports": { ".": ["./missing.js", "./there.js"] } }""", "there.js")]
    public async Task EntryPoints(string packageJson, string entry) =>
        await Assert.That(await Runs(packageJson, (entry, network))).IsEqualTo("Network");

    [Test]
    public async Task FollowsImports()
    {
        const string packageJson =
            """
            {
              "type": "module",
              "imports": { "#net": "./src/net.js", "#util/*": "./src/util/*.js" }
            }
            """;
        await Assert.That(await Runs(packageJson, ("index.js", "import '#net';"), ("src/net.js", network))).IsEqualTo("Network");
        await Assert.That(await Runs(packageJson, ("index.js", "import '#util/a';"), ("src/util/a.js", network))).IsEqualTo("Network");
        await Assert.That(await Runs(packageJson, ("index.js", "import './a.js?raw';"), ("a.js", network))).IsEqualTo("Network");
        await Assert.That(await Runs(packageJson, ("index.js", "import '../outside.js';"))).IsEqualTo("");
        // Round and round
        await Assert.That(await Runs("{}", ("index.js", "require('./a');"), ("a.js", "require('./index'); require('fs');"))).IsEqualTo("FileSystem");
    }

    // A dependency published inside the package is code the package brought
    [Test]
    public async Task BundledDependencies() =>
        await Assert.That(
                await Runs(
                    "{}",
                    ("index.js", "require('gadget');"),
                    ("node_modules/gadget/package.json", """{ "main": "main.js" }"""),
                    ("node_modules/gadget/main.js", network),
                    ("node_modules/other/index.js", "require('child_process');")))
            .IsEqualTo("Network");

    // A shell script is there to run other programs
    [Test]
    public async Task ShellScript() =>
        await Assert.That(await Runs("""{ "bin": "run" }""", ("run", "#!/bin/sh\necho hello\n"))).IsEqualTo("Processes");
}
