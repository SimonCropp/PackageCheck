public class PackageInspectorTests
{
    const string networkSource =
        """
        using System.Net.Http;
        public class Widget
        {
            public string Fetch() => new HttpClient().GetStringAsync("https://example.com").Result;
        }
        """;

    [Test]
    public async Task BuildTimeCode()
    {
        var targets =
            """
            <Project>
              <UsingTask TaskName="Stamp" TaskFactory="RoslynCodeTaskFactory" AssemblyFile="$(MSBuildToolsPath)\Microsoft.Build.Tasks.Core.dll" />
              <Target Name="AcmeWidget" BeforeTargets="Build">
                <Exec Command="echo hello" />
                <DownloadFile SourceUrl="https://example.com/file" DestinationFolder="$(IntermediateOutputPath)" />
              </Target>
            </Project>
            """;
        var package = PackageFactory.Create(
            "Acme.Widget",
            "1.0.0",
            PackageFactory.SourceMetadata,
            ("build/Acme.Widget.targets", PackageFactory.Text(targets)),
            ("analyzers/dotnet/cs/Acme.Widget.Analyzer.dll", Compiler.Compile("public class Analyzer;", "Acme.Widget.Analyzer")),
            ("tools/install.ps1", PackageFactory.Text("Write-Host 'installed'")),
            ("contentFiles/cs/any/Helper.cs", PackageFactory.Text("class Helper;")),
            ("lib/net8.0/Acme.Widget.dll", Compiler.Compile("public class Widget;")));

        await Verify(await PackageFactory.Inspect(package));
    }

    // The targets a package ships to say a framework is unsupported can do nothing else, and a package
    // does not become one that runs code at build time by adding them
    [Test]
    public async Task BuildFilesThatOnlyWarn()
    {
        var warning =
            """
            <Project InitialTargets="NETStandardCompatError_Acme_Widget_net462">
              <Target Name="NETStandardCompatError_Acme_Widget_net462" Condition="'$(SuppressTfmSupportBuildWarnings)' == ''">
                <Warning Text="Acme.Widget 1.0.0 doesn't support $(TargetFramework) and has not been tested with it." />
              </Target>
            </Project>
            """;
        var setsAProperty =
            """
            <Project>
              <PropertyGroup>
                <CscToolPath>$(MSBuildThisFileDirectory)</CscToolPath>
              </PropertyGroup>
            </Project>
            """;

        static async Task<string> Hooks(string targets)
        {
            var package = PackageFactory.Create(
                "Acme.Widget",
                "1.0.0",
                "",
                ("buildTransitive/net461/Acme.Widget.targets", PackageFactory.Text(targets)),
                ("lib/net8.0/Acme.Widget.dll", Compiler.Compile("public class Widget;")));
            var facts = await PackageFactory.Inspect(package);
            return string.Join(", ", facts.BuildHooks);
        }

        await Assert.That(await Hooks(warning)).IsEqualTo("");
        await Assert.That(await Hooks(setsAProperty)).IsEqualTo("MSBuild files");
        await Assert.That(await Hooks("this is not xml")).IsEqualTo("MSBuild files");
    }

    // Code that a consuming project does not reference is reported apart from code that it does
    [Test]
    public async Task ToolCodeIsNotRunTimeCode()
    {
        var package = PackageFactory.Create(
            "Acme.Widget",
            "1.0.0",
            "",
            ("lib/net8.0/Acme.Widget.dll", Compiler.Compile("public class Widget;")),
            ("tools/viewer/Acme.Viewer.dll", Compiler.Compile(networkSource, "Acme.Viewer")));

        var facts = await PackageFactory.Inspect(package);

        await Assert.That(string.Join(", ", facts.RuntimeCapabilities)).IsEqualTo("");
        await Assert.That(string.Join(", ", facts.ToolCapabilities)).IsEqualTo("Network");
    }

    [Test]
    public async Task SourceLinked()
    {
        var assembly = Compiler.CompileSourceLinked(
            "public class Widget;",
            $"https://raw.githubusercontent.com/acme/widget/{PackageFactory.Commit}/*");
        var package = PackageFactory.Create(
            "Acme.Widget",
            "1.0.0",
            PackageFactory.SourceMetadata,
            ("lib/net8.0/Acme.Widget.dll", assembly));

        var facts = await PackageFactory.Inspect(package);

        await Verify(
            new
            {
                facts.Repository,
                facts.Commit,
                facts.Source,
                Integrity = IntegrityRules.Evaluate(facts)
            });
    }

    [Test]
    public async Task SourceLinkToAnotherCommit()
    {
        var assembly = Compiler.CompileSourceLinked(
            "public class Widget;",
            "https://raw.githubusercontent.com/acme/widget/ffffffffffffffffffffffffffffffffffffffff/*");
        var package = PackageFactory.Create(
            "Acme.Widget",
            "1.0.0",
            PackageFactory.SourceMetadata,
            ("lib/net8.0/Acme.Widget.dll", assembly));

        await Verify(IntegrityRules.Evaluate(await PackageFactory.Inspect(package)));
    }

    [Test]
    public async Task NoSymbols()
    {
        var package = PackageFactory.Create(
            "Acme.Widget",
            "1.0.0",
            PackageFactory.SourceMetadata,
            ("lib/net8.0/Acme.Widget.dll", Compiler.Compile("public class Widget;")));

        await Verify(IntegrityRules.Evaluate(await PackageFactory.Inspect(package)));
    }

    [Test]
    public async Task NoSourceNamed()
    {
        var package = PackageFactory.Create(
            "Acme.Widget",
            "1.0.0",
            "",
            ("lib/net8.0/Acme.Widget.dll", Compiler.Compile("public class Widget;")));

        await Verify(IntegrityRules.Evaluate(await PackageFactory.Inspect(package)));
    }
}
