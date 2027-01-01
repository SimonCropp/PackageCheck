namespace PackageCheck;

/// <summary>
/// The files in an npm package that something can be read from. The rest are looked at only for whether
/// they are native code.
/// </summary>
sealed class NpmArchive
{
    // More than any package has reason to hold. Past these the file is not what it claims to be.
    const long totalLimit = 2L * 1024 * 1024 * 1024;
    const int scriptLimit = 64 * 1024 * 1024;

    static readonly string[] nativeExtensions = [".node", ".dll", ".exe", ".so", ".dylib", ".a"];

    /// <summary>
    /// Scripts and package.json files, by path from the root of the package. The text of a file too large
    /// to read is null.
    /// </summary>
    public Dictionary<string, string?> Files { get; } = new(StringComparer.Ordinal);

    public bool Native { get; private set; }

    public bool HasNativeBuild { get; private set; }

    public static async Task<NpmArchive> Read(Stream package, Cancel cancel)
    {
        var archive = new NpmArchive();
        await using var unpacked = new GZipStream(package, CompressionMode.Decompress, true);
        await using var reader = new TarReader(unpacked);
        var total = 0L;
        while (await Next(reader, cancel) is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile))
            {
                continue;
            }

            total += entry.Length;
            if (total > totalLimit)
            {
                throw new InvalidDataException("The package unpacks to more than is reasonable, so it was not read.");
            }

            if (PathOf(entry.Name) is { } path)
            {
                await archive.Add(path, entry, cancel);
            }
        }

        return archive;
    }

    // An archive is meant to end with two empty blocks. The ones npm itself makes to hold a name do not have
    // them, and npm unpacks any archive that just stops.
    static async Task<TarEntry?> Next(TarReader reader, Cancel cancel)
    {
        try
        {
            return await reader.GetNextEntryAsync(cancellationToken: cancel);
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }

    // Everything is inside one folder, nearly always called "package". npm drops that folder whatever it
    // is called.
    static string? PathOf(string name)
    {
        var segments = name
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(_ => _ != ".")
            .Skip(1)
            .ToList();
        if (segments.Count == 0 || segments.Contains(".."))
        {
            return null;
        }

        return string.Join('/', segments);
    }

    async Task Add(string path, TarEntry entry, Cancel cancel)
    {
        if (path == "binding.gyp")
        {
            HasNativeBuild = true;
        }

        var name = path[(path.LastIndexOf('/') + 1)..];
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (nativeExtensions.Contains(extension))
        {
            Native = true;
            return;
        }

        var isScript = extension is ".js" or ".cjs" or ".mjs";
        if (!isScript && name != "package.json" && extension.Length > 0)
        {
            return;
        }

        if (entry.DataStream is not { } data)
        {
            Files[path] = "";
            return;
        }

        if (entry.Length > scriptLimit)
        {
            // A file with no extension that is this large is a program and not a script
            if (extension.Length > 0)
            {
                Files[path] = null;
                return;
            }

            var start = new byte[4];
            await data.ReadAtLeastAsync(start, start.Length, false, cancel);
            Native |= IsNative(start);
            return;
        }

        using var buffer = new MemoryStream();
        await data.CopyToAsync(buffer, cancel);
        var bytes = buffer.GetBuffer().AsMemory(0, (int) buffer.Length);
        if (extension.Length == 0 && IsNative(bytes.Span))
        {
            Native = true;
            return;
        }

        // When a path is there twice, the last one is what unpacking leaves behind
        Files[path] = Encoding.UTF8.GetString(bytes.Span).TrimStart('\uFEFF');
    }

    // How a program or library starts on Windows, on Linux, and on macOS
    static bool IsNative(ByteSpan start) =>
        start.StartsWith("MZ"u8) ||
        start.StartsWith("\u007fELF"u8) ||
        (start.Length >= 4 &&
         BinaryPrimitives.ReadUInt32BigEndian(start) is
             0xFEEDFACE or
             0xFEEDFACF or
             0xCEFAEDFE or
             0xCFFAEDFE or
             0xCAFEBABE);
}
