/// <summary>
/// Compiles source into an assembly in memory, so a test can say exactly what code a package holds.
/// </summary>
static class Compiler
{
    static readonly List<MetadataReference> references = ((string) AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Select(MetadataReference (_) => MetadataReference.CreateFromFile(_))
        .ToList();

    public static byte[] Compile(string source, string name = "Acme.Widget") =>
        Emit(source, name, (compilation, stream) => compilation.Emit(stream));

    /// <summary>
    /// A reference assembly: the signatures of the source, with every body removed.
    /// </summary>
    public static byte[] CompileReference(string source, string name = "Acme.Widget") =>
        Emit(source, name, (compilation, stream) => compilation.Emit(stream, options: new(metadataOnly: true)));

    /// <summary>
    /// An assembly with an embedded PDB whose Source Link maps every file to the given URL.
    /// </summary>
    public static byte[] CompileSourceLinked(string source, string sourceLinkUrl, string name = "Acme.Widget") =>
        Emit(
            source,
            name,
            (compilation, stream) =>
            {
                var json = $$$"""{"documents":{"C:\\src\\*":"{{{sourceLinkUrl}}}"}}""";
                using var sourceLink = new MemoryStream(Encoding.UTF8.GetBytes(json));
                return compilation.Emit(
                    stream,
                    options: new(debugInformationFormat: DebugInformationFormat.Embedded),
                    sourceLinkStream: sourceLink);
            });

    static byte[] Emit(string source, string name, Func<CSharpCompilation, Stream, EmitResult> emit)
    {
        var tree = CSharpSyntaxTree.ParseText(source, path: @"C:\src\Widget.cs", encoding: Encoding.UTF8);
        var options = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Release,
            deterministic: true);
        var compilation = CSharpCompilation.Create(name, [tree], references, options);
        using var stream = new MemoryStream();
        var result = emit(compilation, stream);
        if (!result.Success)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
        }

        return stream.ToArray();
    }
}
