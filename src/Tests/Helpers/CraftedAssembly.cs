using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

/// <summary>
/// Writes an assembly table by table, for the shapes no compiler produces.
/// </summary>
/// <remarks>
/// It holds one public type, with one public method. It also names HttpClient, which nothing in it uses:
/// the Network capability is found only when everything in the assembly is taken as able to run.
/// </remarks>
static class CraftedAssembly
{
    /// <summary>
    /// The public type every assembly has. The first type added gets the row after it.
    /// </summary>
    public const int WidgetRow = 2;

    /// <param name="add">Adds to the tables.</param>
    /// <param name="code">The body of the public method, which only returns when this is left out.</param>
    public static byte[] Build(Action<MetadataBuilder> add, Func<MetadataBuilder, byte[]>? code = null)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("Acme.Widget.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(metadata.GetOrAddString("Acme.Widget"), new(1, 0, 0, 0), default, default, default, default);
        AddType(metadata, "<Module>", default);
        AddType(metadata, "Widget", TypeAttributes.Public);
        AddMember(metadata, HttpClient(metadata), "Dispose");
        add(metadata);

        var instructions = new BlobBuilder();
        instructions.WriteBytes(code?.Invoke(metadata) ?? []);
        instructions.WriteByte((byte) ILOpCode.Ret);
        var bodies = new BlobBuilder();
        var body = new MethodBodyStreamEncoder(bodies).AddMethodBody(new InstructionEncoder(instructions));
        metadata.AddMethodDefinition(
            MethodAttributes.Public | MethodAttributes.Static,
            MethodImplAttributes.IL,
            metadata.GetOrAddString("Go"),
            Signature(metadata),
            body,
            default);

        var file = new BlobBuilder();
        new ManagedPEBuilder(
                PEHeaderBuilder.CreateLibraryHeader(),
                new(metadata, suppressValidation: true),
                bodies)
            .Serialize(file);
        return file.ToArray();
    }

    public static TypeDefinitionHandle AddType(MetadataBuilder metadata, string name, TypeAttributes attributes, EntityHandle baseType = default)
    {
        // The one method belongs to Widget. Types after it start past the end of the methods.
        var firstMethod = 1;
        if (metadata.GetRowCount(TableIndex.TypeDef) >= WidgetRow)
        {
            firstMethod = 2;
        }

        return metadata.AddTypeDefinition(
            attributes,
            default,
            metadata.GetOrAddString(name),
            baseType,
            MetadataTokens.FieldDefinitionHandle(1),
            MetadataTokens.MethodDefinitionHandle(firstMethod));
    }

    /// <summary>
    /// The instruction that calls a member of a type that is named through a signature.
    /// </summary>
    public static byte[] CallThrough(MetadataBuilder metadata, byte[] signature)
    {
        var type = metadata.AddTypeSpecification(metadata.GetOrAddBlob(signature));
        var token = MetadataTokens.GetToken(AddMember(metadata, type, "Go"));
        return [(byte) ILOpCode.Call, .. BitConverter.GetBytes(token)];
    }

    static MemberReferenceHandle AddMember(MetadataBuilder metadata, EntityHandle type, string name) =>
        metadata.AddMemberReference(type, metadata.GetOrAddString(name), Signature(metadata));

    static TypeReferenceHandle HttpClient(MetadataBuilder metadata)
    {
        var assembly = metadata.AddAssemblyReference(metadata.GetOrAddString("System.Net.Http"), new(8, 0, 0, 0), default, default, default, default);
        return metadata.AddTypeReference(assembly, metadata.GetOrAddString("System.Net.Http"), metadata.GetOrAddString("HttpClient"));
    }

    static BlobHandle Signature(MetadataBuilder metadata)
    {
        var signature = new BlobBuilder();
        new BlobEncoder(signature)
            .MethodSignature()
            .Parameters(0, _ => _.Void(), _ =>
            {
            });
        return metadata.GetOrAddBlob(signature);
    }
}
