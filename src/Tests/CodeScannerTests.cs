using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

public class CodeScannerTests
{
    static string Scan(byte[] assembly)
    {
        using var stream = new MemoryStream(assembly);
        var facts = AssemblyInspector.Inspect("lib/net8.0/Acme.Widget.dll", stream)!;
        return string.Join(", ", facts.Capabilities.Order());
    }

    static string Scan(string source) =>
        Scan(Compiler.Compile(source));

    [Test]
    public async Task PublicMethod()
    {
        var capabilities = Scan(
            """
            using System.Net.Http;
            public class Widget
            {
                public string Fetch() => new HttpClient().GetStringAsync("https://example.com").Result;
            }
            """);
        await Assert.That(capabilities).IsEqualTo("Network");
    }

    // The shape of a polyfill library: helpers compiled into the assembly that nothing calls
    [Test]
    public async Task HelperNothingCalls()
    {
        var capabilities = Scan(
            """
            using System.Diagnostics;
            using System.Net.Http;
            public class Widget
            {
                public int Add(int left, int right) => left + right;
            }
            static class Polyfill
            {
                public static string Fetch(HttpClient client) => client.GetStringAsync("https://example.com").Result;
                public static void Run() => Process.Start("cmd");
            }
            """);
        await Assert.That(capabilities).IsEqualTo("");
    }

    [Test]
    public async Task HelperCalledFromPublicMethod()
    {
        var capabilities = Scan(
            """
            using System.Net.Http;
            public class Widget
            {
                public string Fetch() => Helper.Fetch(new HttpClient());
            }
            static class Helper
            {
                public static string Fetch(HttpClient client) => client.GetStringAsync("https://example.com").Result;
            }
            """);
        await Assert.That(capabilities).IsEqualTo("Network");
    }

    [Test]
    public async Task AsyncMethod()
    {
        var capabilities = Scan(
            """
            using System.Net.Http;
            using System.Threading.Tasks;
            public class Widget
            {
                public async Task<string> Fetch()
                {
                    using var client = new HttpClient();
                    return await client.GetStringAsync("https://example.com");
                }
            }
            """);
        await Assert.That(capabilities).IsEqualTo("Network");
    }

    [Test]
    public async Task Iterator()
    {
        var capabilities = Scan(
            """
            using System.Collections.Generic;
            using System.IO;
            public class Widget
            {
                public IEnumerable<string> Lines(string path)
                {
                    foreach (var line in File.ReadLines(path))
                    {
                        yield return line;
                    }
                }
            }
            """);
        await Assert.That(capabilities).IsEqualTo("FileSystem");
    }

    [Test]
    public async Task Lambda()
    {
        var capabilities = Scan(
            """
            using System;
            using System.IO;
            public class Widget
            {
                public Func<string, string> Reader() => path => File.ReadAllText(path);
            }
            """);
        await Assert.That(capabilities).IsEqualTo("FileSystem");
    }

    [Test]
    public async Task InterfaceMethodOfTypeThatIsCreated()
    {
        var capabilities = Scan(
            """
            using System;
            using System.Diagnostics;
            public class Widget
            {
                public IDisposable Create() => new Runner();
            }
            class Runner : IDisposable
            {
                public void Dispose() => Process.Start("cmd");
            }
            """);
        await Assert.That(capabilities).IsEqualTo("Processes");
    }

    [Test]
    public async Task InterfaceMethodOfTypeThatIsNeverCreated()
    {
        var capabilities = Scan(
            """
            using System;
            using System.Diagnostics;
            public class Widget
            {
                public int Add(int left, int right) => left + right;
            }
            class Runner : IDisposable
            {
                public void Dispose() => Process.Start("cmd");
            }
            """);
        await Assert.That(capabilities).IsEqualTo("");
    }

    [Test]
    public async Task StaticConstructor()
    {
        var capabilities = Scan(
            """
            using System;
            public class Widget
            {
                public int Add(int left, int right) => left + right;
            }
            static class Settings
            {
                static readonly string home = Environment.GetEnvironmentVariable("HOME");
            }
            """);
        await Assert.That(capabilities).IsEqualTo("EnvironmentVariables");
    }

    [Test]
    public async Task MethodOfGenericTypeDefinedInTheAssembly()
    {
        var capabilities = Scan(
            """
            using System.Net.Http;
            public class Widget
            {
                public string Fetch() => new Box<int>().Send();
            }
            class Box<T>
            {
                public string Send() => new HttpClient().GetStringAsync("https://example.com").Result;
            }
            """);
        await Assert.That(capabilities).IsEqualTo("Network");
    }

    [Test]
    public async Task CompiledExpression()
    {
        var capabilities = Scan(
            """
            using System;
            using System.Linq.Expressions;
            public class Widget
            {
                public Func<int> Build(Expression<Func<int>> expression) => expression.Compile();
            }
            """);
        await Assert.That(capabilities).IsEqualTo("CodeGeneration");
    }

    [Test]
    public async Task PlatformInvoke()
    {
        var capabilities = Scan(
            """
            using System.Runtime.InteropServices;
            public class Widget
            {
                [DllImport("kernel32")]
                public static extern int GetCurrentProcessId();
            }
            """);
        await Assert.That(capabilities).IsEqualTo("NativeCalls");
    }

    [Test]
    public async Task ReferenceAssembly()
    {
        var capabilities = Scan(
            Compiler.CompileReference(
                """
                using System.Net.Http;
                public class Widget
                {
                    public string Fetch() => new HttpClient().GetStringAsync("https://example.com").Result;
                }
                """));
        await Assert.That(capabilities).IsEqualTo("");
    }

    // An interface has no base type, and neither has the type that holds a module's own members
    [Test]
    public async Task APublicInterfaceChangesNothing()
    {
        var capabilities = Scan(
            """
            using System.Diagnostics;
            public interface IWidget
            {
                int Add(int left, int right);
            }
            static class Polyfill
            {
                public static void Run() => Process.Start("cmd");
            }
            """);
        await Assert.That(capabilities).IsEqualTo("");
    }

    // The rest are assemblies made to stop them being read. Each once ended the process or never finished.

    [Test]
    [Arguments(1)]
    [Arguments(3)]
    public async Task TypesNestedInsideThemselves(int count)
    {
        var assembly = CraftedAssembly.Build(metadata =>
        {
            var types = Enumerable
                .Range(0, count)
                .Select(_ => CraftedAssembly.AddType(metadata, $"Type{_}", TypeAttributes.NestedPublic))
                .ToList();
            for (var index = 0; index < count; index++)
            {
                metadata.AddNestedType(types[index], types[(index + 1) % count]);
            }
        });
        await Assert.That(Scan(assembly)).IsEqualTo("Network");
    }

    [Test]
    public async Task TypesNestedDeeply()
    {
        var assembly = CraftedAssembly.Build(metadata =>
        {
            var outer = MetadataTokens.TypeDefinitionHandle(CraftedAssembly.WidgetRow);
            for (var index = 0; index < 100_000; index++)
            {
                var inner = CraftedAssembly.AddType(metadata, "Inner", TypeAttributes.NestedPublic);
                metadata.AddNestedType(inner, outer);
                outer = inner;
            }
        });
        await Assert.That(Scan(assembly)).IsEqualTo("");
    }

    [Test]
    public async Task TypesDerivedDeeply()
    {
        var assembly = CraftedAssembly.Build(metadata =>
        {
            const int count = 100_000;
            for (var index = 1; index < count; index++)
            {
                CraftedAssembly.AddType(metadata, "Derived", TypeAttributes.Public, MetadataTokens.TypeDefinitionHandle(CraftedAssembly.WidgetRow + index + 1));
            }

            CraftedAssembly.AddType(metadata, "Base", TypeAttributes.Public);
        });
        await Assert.That(Scan(assembly)).IsEqualTo("");
    }

    // A switch says how many targets follow it. Fewer than none leads back to what was already read.
    [Test]
    [Arguments(-2)]
    [Arguments(int.MinValue)]
    [Arguments(int.MaxValue)]
    public async Task ASwitchThatLeadsNowhere(int targets)
    {
        var assembly = CraftedAssembly.Build(
            _ =>
            {
            },
            _ => [0, 0, 0, (byte) ILOpCode.Switch, .. BitConverter.GetBytes(targets)]);
        await Assert.That(Scan(assembly)).IsEqualTo("Network");
    }

    [Test]
    public async Task ASignatureThatNamesItself()
    {
        const byte optionalModifier = 0x1F;
        const byte firstTypeSpecification = (1 << 2) | 2;
        var assembly = CraftedAssembly.Build(
            _ =>
            {
            },
            _ => CraftedAssembly.CallThrough(_, [optionalModifier, firstTypeSpecification, (byte) SignatureTypeCode.Int32]));
        await Assert.That(Scan(assembly)).IsEqualTo("");
    }

    [Test]
    public async Task ASignatureOfManyLayers()
    {
        var layers = Enumerable.Repeat((byte) SignatureTypeCode.Pointer, 200_000);
        var assembly = CraftedAssembly.Build(
            _ =>
            {
            },
            _ => CraftedAssembly.CallThrough(_, [.. layers, (byte) SignatureTypeCode.Int32]));
        await Assert.That(Scan(assembly)).IsEqualTo("");
    }
}
