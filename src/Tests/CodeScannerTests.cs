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
}
