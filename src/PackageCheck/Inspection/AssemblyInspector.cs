namespace PackageCheck;

record AssemblyFacts(string Path)
{
    public bool IsReference { get; init; }

    public IReadOnlySet<Capability> Capabilities { get; init; } = new HashSet<Capability>();

    public bool Deterministic { get; init; }

    public bool HasSymbols { get; init; }

    public IReadOnlyList<string> SourceLinks { get; init; } = [];

    public bool Obfuscated { get; init; }
}

static class AssemblyInspector
{
    static readonly Guid sourceLinkKind = new("CC110556-A091-4D38-9FEC-25AB9A351A6A");

    static readonly HashSet<string> obfuscatorMarkers =
    [
        with(StringComparer.Ordinal),
        "ConfusedByAttribute",
        "DotfuscatorAttribute",
        "ObfuscatedByGoliath",
        "PoweredByAttribute",
        "BabelObfuscatorAttribute",
        "BabelAttribute",
        "YanoAttribute",
        "ZYXDNGuarder",
        "ProtectedWithCryptoObfuscatorAttribute",
        "ObfuscatedByAgileDotNetAttribute",
        "ObfuscatedByCliSecureAttribute",
        "ProcessedByXenocode"
    ];

    /// <summary>
    /// Returns null when the stream is not a managed assembly.
    /// </summary>
    public static AssemblyFacts? Inspect(string path, Stream stream)
    {
        try
        {
            using var portableExecutable = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (!portableExecutable.HasMetadata)
            {
                return null;
            }

            var reader = portableExecutable.GetMetadataReader();
            var attributes = ReadAttributeNames(reader);
            var debugEntries = portableExecutable.ReadDebugDirectory();
            var facts = new AssemblyFacts(path)
            {
                IsReference = attributes.Contains("ReferenceAssemblyAttribute"),
                Capabilities = CodeScanner.Scan(portableExecutable, reader),
                Deterministic = debugEntries.Any(_ => _.Type == DebugDirectoryEntryType.Reproducible),
                Obfuscated = attributes.Overlaps(obfuscatorMarkers) || HasScrambledNames(reader)
            };

            var embedded = debugEntries.FirstOrDefault(_ => _.Type == DebugDirectoryEntryType.EmbeddedPortablePdb);
            if (embedded.DataSize == 0)
            {
                return facts;
            }

            using var provider = portableExecutable.ReadEmbeddedPortablePdbDebugDirectoryData(embedded);
            return facts with
            {
                HasSymbols = true,
                SourceLinks = ReadSourceLinks(provider.GetMetadataReader())
            };
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads Source Link mappings from a portable PDB that ships beside an assembly. Returns null when
    /// the stream is not a portable PDB.
    /// </summary>
    public static IReadOnlyList<string>? ReadSourceLinks(Stream symbols)
    {
        try
        {
            using var provider = MetadataReaderProvider.FromPortablePdbStream(symbols, MetadataStreamOptions.LeaveOpen);
            return ReadSourceLinks(provider.GetMetadataReader());
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    static IReadOnlyList<string> ReadSourceLinks(MetadataReader symbols)
    {
        var links = new List<string>();
        foreach (var handle in symbols.GetCustomDebugInformation(EntityHandle.ModuleDefinition))
        {
            var information = symbols.GetCustomDebugInformation(handle);
            if (symbols.GetGuid(information.Kind) != sourceLinkKind)
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(symbols.GetBlobBytes(information.Value));
                if (!document.RootElement.TryGetProperty("documents", out var documents) ||
                    documents.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                foreach (var mapping in documents.EnumerateObject())
                {
                    if (mapping.Value.GetString() is { } url)
                    {
                        links.Add(url);
                    }
                }
            }
            catch (JsonException)
            {
                // A malformed Source Link document is the same as none
            }
        }

        return links;
    }

    static HashSet<string> ReadAttributeNames(MetadataReader reader)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var handle in reader.CustomAttributes)
        {
            var attribute = reader.GetCustomAttribute(handle);
            // Only attributes on the assembly or its module say something about the assembly as a whole
            if (attribute.Parent.Kind is not (HandleKind.AssemblyDefinition or HandleKind.ModuleDefinition))
            {
                continue;
            }

            if (AttributeTypeName(reader, attribute.Constructor) is { } name)
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>
    /// The simple name of the attribute type a constructor belongs to.
    /// </summary>
    public static string? AttributeTypeName(MetadataReader reader, EntityHandle constructor)
    {
        switch (constructor.Kind)
        {
            case HandleKind.MemberReference:
                var parent = reader.GetMemberReference((MemberReferenceHandle) constructor).Parent;
                if (parent.Kind != HandleKind.TypeReference)
                {
                    return null;
                }

                return reader.GetString(reader.GetTypeReference((TypeReferenceHandle) parent).Name);
            case HandleKind.MethodDefinition:
                var declaring = reader.GetMethodDefinition((MethodDefinitionHandle) constructor).GetDeclaringType();
                return reader.GetString(reader.GetTypeDefinition(declaring).Name);
            default:
                return null;
        }
    }

    // Obfuscators rename types to unprintable or one-letter names. Compilers never do either in bulk.
    static bool HasScrambledNames(MetadataReader reader)
    {
        var total = 0;
        var scrambled = 0;
        foreach (var handle in reader.TypeDefinitions)
        {
            var name = reader.GetString(reader.GetTypeDefinition(handle).Name);
            if (name.Length == 0 || name[0] == '<')
            {
                continue;
            }

            total++;
            if (name.Length == 1 || name.Any(_ => _ > 0x7E || char.IsControl(_)))
            {
                scrambled++;
            }
        }

        return total >= 20 && scrambled * 2 > total;
    }
}
