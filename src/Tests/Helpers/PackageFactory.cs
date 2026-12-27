/// <summary>
/// Builds a .nupkg in memory from a list of files.
/// </summary>
static class PackageFactory
{
    public const string Commit = "0123456789abcdef0123456789abcdef01234567";

    public const string SourceMetadata =
        $"""
         <license type="expression">MIT</license>
         <repository type="git" url="https://github.com/acme/widget.git" commit="{Commit}" />
         """;

    /// <param name="id">The package id.</param>
    /// <param name="version">The package version.</param>
    /// <param name="metadata">Extra elements for the nuspec metadata, as XML.</param>
    /// <param name="files">Each file's path in the package and its content.</param>
    public static byte[] Create(string id, string version, string metadata, params (string Path, byte[] Content)[] files)
    {
        var nuspec =
            $"""
             <?xml version="1.0" encoding="utf-8"?>
             <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
               <metadata>
                 <id>{id}</id>
                 <version>{version}</version>
                 <authors>Acme</authors>
                 <description>A package made for a test.</description>
                 {metadata}
               </metadata>
             </package>
             """;

        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            Add(archive, $"{id}.nuspec", Encoding.UTF8.GetBytes(nuspec));
            foreach (var (path, content) in files)
            {
                Add(archive, path, content);
            }
        }

        return stream.ToArray();
    }

    public static byte[] Text(string text) =>
        Encoding.UTF8.GetBytes(text);

    public static async Task<PackageFacts> Inspect(byte[] package)
    {
        using var stream = new MemoryStream(package);
        return await PackageInspector.Inspect(stream);
    }

    static void Add(ZipArchive archive, string path, byte[] content)
    {
        using var entry = archive.CreateEntry(path).Open();
        entry.Write(content);
    }
}
