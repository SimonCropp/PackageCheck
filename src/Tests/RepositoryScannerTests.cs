public class RepositoryScannerTests
{
    [Test]
    public async Task CentralPackageManagement()
    {
        using var directory = new TempDirectory();
        directory.Write(
            "global.json",
            """
            {
              // comments are allowed here
              "msbuild-sdks": {
                "MSBuild.Sdk.Extras": "3.0.44"
              },
              "sdk": {
                "version": "11.0.101"
              }
            }
            """);
        directory.Write(
            "src/.config/dotnet-tools.json",
            """
            {
              "version": 1,
              "isRoot": true,
              "tools": {
                "fixie.console": {
                  "version": "4.2.0",
                  "commands": ["fixie"]
                }
              }
            }
            """);
        directory.Write(
            "src/Directory.Packages.props",
            """
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                <VerifyVersion>33.9.4</VerifyVersion>
              </PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="Verify" Version="$(VerifyVersion)" />
                <PackageVersion Include="Verify.TUnit" Version="$(VerifyVersion)" />
                <PackageVersion Include="Sep" Version="[0.19.0, 1.0.0)" />
                <PackageVersion Include="Floating" Version="1.*" />
                <PackageVersion Include="Undefined" Version="$(NotSetAnywhere)" />
              </ItemGroup>
            </Project>
            """);
        directory.Write(
            "src/Tests/Tests.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="Verify.TUnit" />
                <PackageReference Include="Pinned" VersionOverride="2.0.0" />
                <PackageReference Include="Legacy">
                  <Version>1.2.3</Version>
                </PackageReference>
              </ItemGroup>
            </Project>
            """);
        // Build output is never read: a package referenced only from there is not one the repository asks for
        directory.Write(
            "src/Tests/bin/Debug/Copied.csproj",
            """
            <Project>
              <ItemGroup>
                <PackageReference Include="OnlyInBuildOutput" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """);

        var result = RepositoryScanner.Scan(directory.Path);

        await Verify(
            new
            {
                result.Packages,
                result.Unresolved
            });
    }

    [Test]
    public async Task TransitiveFromRestoredProject()
    {
        using var directory = new TempDirectory();
        directory.Write(
            "src/App/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="Verify" Version="33.9.4" />
              </ItemGroup>
            </Project>
            """);
        directory.Write(
            "src/App/obj/project.assets.json",
            """
            {
              "version": 3,
              "libraries": {
                "Verify/33.9.4": { "type": "package" },
                "Argon/0.41.0": { "type": "package" },
                "Shared/1.0.0": { "type": "project" }
              }
            }
            """);

        var direct = RepositoryScanner.Scan(directory.Path);
        var transitive = RepositoryScanner.Scan(directory.Path, true);

        await Verify(
            new
            {
                direct = direct.Packages,
                transitive = transitive.Packages
            });
    }

    [Test]
    public async Task FindsRepositoriesInsideADirectory()
    {
        using var directory = new TempDirectory();
        directory.AddRepository("Beta");
        directory.AddRepository("Alpha");
        Directory.CreateDirectory(Path.Combine(directory.Path, "NotARepository"));

        var found = RepositoryScanner.FindRepositories([directory.Path]);

        await Assert.That(string.Join(", ", found.Select(Path.GetFileName))).IsEqualTo("Alpha, Beta");
    }

    [Test]
    public async Task ARepositoryIsItself()
    {
        using var directory = new TempDirectory();
        var repository = directory.AddRepository("Alpha");
        Directory.CreateDirectory(Path.Combine(repository, "nested", ".git"));

        var found = RepositoryScanner.FindRepositories([repository]);

        await Assert.That(string.Join(", ", found.Select(Path.GetFileName))).IsEqualTo("Alpha");
    }
}
