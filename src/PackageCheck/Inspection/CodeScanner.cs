using System.Reflection.Emit;
using System.Reflection.Metadata.Ecma335;

namespace PackageCheck;

/// <summary>
/// Works out what the code in an assembly can do, counting only code that something outside the assembly
/// can cause to run. Helper source compiled into an assembly and never called (a polyfill library, for
/// one) gives the assembly no capability.
/// </summary>
/// <remarks>
/// Starts from what a consumer can reach (public and protected members of visible types, static
/// constructors, the entry point) and follows calls from there. A type's virtual methods count once the
/// type is created or named in reachable code. Code reached only by reflection, or only from an assembly
/// named in InternalsVisibleTo, is not seen.
/// </remarks>
sealed class CodeScanner
{
    static readonly OperandType[] oneByte = OperandTable(false);
    static readonly OperandType[] twoByte = OperandTable(true);

    // Marks a name from the provider as a type defined in the assembly being read, followed by its row
    const char ownType = '\u0001';

    readonly PEReader portableExecutable;
    readonly MetadataReader reader;
    readonly OwnTypeNames names;
    readonly HashSet<TypeDefinitionHandle> live = [];
    readonly HashSet<MethodDefinitionHandle> reached = [];
    readonly Queue<MethodDefinitionHandle> pending = new();
    readonly HashSet<Capability> capabilities = [];

    CodeScanner(PEReader portableExecutable, MetadataReader reader)
    {
        this.portableExecutable = portableExecutable;
        this.reader = reader;
        names = new();
    }

    public static HashSet<Capability> Scan(PEReader portableExecutable, MetadataReader reader)
    {
        try
        {
            return new CodeScanner(portableExecutable, reader).Walk();
        }
        catch (BadImageFormatException)
        {
            // A body that cannot be followed is treated as if everything in the assembly can run
            return ScanEverything(reader);
        }
    }

    static OperandType[] OperandTable(bool twoByteCodes)
    {
        var table = new OperandType[256];
        Array.Fill(table, OperandType.InlineNone);
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode code || code.Size == 2 != twoByteCodes)
            {
                continue;
            }

            table[unchecked((ushort) code.Value) & 0xFF] = code.OperandType;
        }

        return table;
    }

    static HashSet<Capability> ScanEverything(MetadataReader reader)
    {
        var found = new HashSet<Capability>();
        var names = new OwnTypeNames();
        foreach (var handle in reader.MemberReferences)
        {
            var member = reader.GetMemberReference(handle);
            if (ParentName(reader, member.Parent, names) is { } type &&
                CapabilityRules.Match(type, reader.GetString(member.Name)) is { } capability)
            {
                found.Add(capability);
            }
        }

        if (reader.MethodDefinitions.Any(_ => (reader.GetMethodDefinition(_).Attributes & MethodAttributes.PinvokeImpl) != 0))
        {
            found.Add(Capability.NativeCalls);
        }

        return found;
    }

    HashSet<Capability> Walk()
    {
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            var visible = IsVisible(handle);
            if (visible)
            {
                MarkLive(handle);
            }

            foreach (var methodHandle in type.GetMethods())
            {
                var method = reader.GetMethodDefinition(methodHandle);
                var access = method.Attributes & MethodAttributes.MemberAccessMask;
                var callable = visible && access is MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem;
                // A static constructor runs when its type is first touched, by code this walk may not see
                if (callable || reader.StringComparer.Equals(method.Name, ".cctor"))
                {
                    Reach(methodHandle);
                }
            }
        }

        var header = portableExecutable.PEHeaders.CorHeader;
        if (header != null &&
            (header.Flags & CorFlags.NativeEntryPoint) == 0 &&
            header.EntryPointTokenOrRelativeVirtualAddress != 0)
        {
            Follow(MetadataTokens.EntityHandle(header.EntryPointTokenOrRelativeVirtualAddress));
        }

        while (pending.TryDequeue(out var next))
        {
            Visit(next);
        }

        return capabilities;
    }

    bool IsVisible(TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        return (type.Attributes & TypeAttributes.VisibilityMask) switch
        {
            TypeAttributes.Public => true,
            TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem => IsVisible(type.GetDeclaringType()),
            _ => false
        };
    }

    void Reach(MethodDefinitionHandle handle)
    {
        if (!reached.Add(handle))
        {
            return;
        }

        pending.Enqueue(handle);
        var method = reader.GetMethodDefinition(handle);
        // Creating an instance is what makes a type's overrides and interface methods callable
        if (reader.StringComparer.Equals(method.Name, ".ctor"))
        {
            MarkLive(method.GetDeclaringType());
        }
    }

    void MarkLive(TypeDefinitionHandle handle)
    {
        if (!live.Add(handle))
        {
            return;
        }

        var type = reader.GetTypeDefinition(handle);
        foreach (var methodHandle in type.GetMethods())
        {
            if ((reader.GetMethodDefinition(methodHandle).Attributes & MethodAttributes.Virtual) != 0)
            {
                Reach(methodHandle);
            }
        }

        // Virtual methods a live type inherits from a base in this assembly can be called on it too
        if (type.BaseType.Kind == HandleKind.TypeDefinition)
        {
            MarkLive((TypeDefinitionHandle) type.BaseType);
        }
    }

    void Visit(MethodDefinitionHandle handle)
    {
        var method = reader.GetMethodDefinition(handle);
        if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0)
        {
            capabilities.Add(Capability.NativeCalls);
        }

        MarkStateMachine(method);
        if (method.RelativeVirtualAddress == 0)
        {
            return;
        }

        var code = portableExecutable.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
        while (code.RemainingBytes > 0)
        {
            var first = code.ReadByte();
            var operand = first == 0xFE && code.RemainingBytes > 0 ? twoByte[code.ReadByte()] : oneByte[first];
            switch (operand)
            {
                case OperandType.InlineMethod or OperandType.InlineTok or OperandType.InlineType or OperandType.InlineField:
                    Follow(MetadataTokens.EntityHandle(code.ReadInt32()));
                    break;
                case OperandType.InlineSwitch:
                    var targets = code.ReadInt32();
                    code.Offset += 4 * targets;
                    break;
                default:
                    code.Offset += OperandSize(operand);
                    break;
            }
        }
    }

    static int OperandSize(OperandType operand) =>
        operand switch
        {
            OperandType.InlineNone => 0,
            OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
            OperandType.InlineVar => 2,
            OperandType.InlineI8 or OperandType.InlineR => 8,
            _ => 4
        };

    void Follow(EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.MethodDefinition:
                Reach((MethodDefinitionHandle) handle);
                break;
            case HandleKind.MethodSpecification:
                Follow(reader.GetMethodSpecification((MethodSpecificationHandle) handle).Method);
                break;
            case HandleKind.TypeDefinition:
                MarkLive((TypeDefinitionHandle) handle);
                break;
            case HandleKind.MemberReference:
                FollowReference(reader.GetMemberReference((MemberReferenceHandle) handle));
                break;
        }
    }

    void FollowReference(MemberReference member)
    {
        if (ParentName(reader, member.Parent, names) is not { } type)
        {
            return;
        }

        if (type.Length == 0 || type[0] != ownType)
        {
            if (CapabilityRules.Match(type, reader.GetString(member.Name)) is { } capability)
            {
                capabilities.Add(capability);
            }

            return;
        }

        // A member of a generic type defined here is named through the instantiation, not directly.
        // Every method of that name on the type is taken as reached.
        if (!int.TryParse(type.AsSpan(1), out var row))
        {
            return;
        }

        var memberName = reader.GetString(member.Name);
        foreach (var methodHandle in reader.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(row)).GetMethods())
        {
            if (reader.StringComparer.Equals(reader.GetMethodDefinition(methodHandle).Name, memberName))
            {
                Reach(methodHandle);
            }
        }
    }

    // An async method or iterator hands its body to a compiler-made type that nothing calls by name.
    // The attribute on the method is the only link to it.
    void MarkStateMachine(MethodDefinition method)
    {
        foreach (var handle in method.GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            var name = AssemblyInspector.AttributeTypeName(reader, attribute.Constructor);
            if (name == null || !name.EndsWith("StateMachineAttribute", StringComparison.Ordinal))
            {
                continue;
            }

            var blob = reader.GetBlobReader(attribute.Value);
            if (blob.Length < 4 || blob.ReadUInt16() != 1 || blob.ReadSerializedString() is not { } typeName)
            {
                continue;
            }

            var qualifier = typeName.IndexOf(',');
            if (qualifier >= 0)
            {
                typeName = typeName[..qualifier];
            }

            var simpleName = typeName[(typeName.LastIndexOf('+') + 1)..];
            foreach (var nested in reader.GetTypeDefinition(method.GetDeclaringType()).GetNestedTypes())
            {
                if (reader.StringComparer.Equals(reader.GetTypeDefinition(nested).Name, simpleName))
                {
                    MarkLive(nested);
                }
            }
        }
    }

    static string? ParentName(MetadataReader reader, EntityHandle parent, OwnTypeNames names)
    {
        try
        {
            return parent.Kind switch
            {
                HandleKind.TypeReference => names.GetTypeFromReference(reader, (TypeReferenceHandle) parent, 0),
                HandleKind.TypeDefinition => names.GetTypeFromDefinition(reader, (TypeDefinitionHandle) parent, 0),
                HandleKind.TypeSpecification => reader
                    .GetTypeSpecification((TypeSpecificationHandle) parent)
                    .DecodeSignature(names, null),
                _ => null
            };
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reduces a type signature to the type it is built on: the full name of a type from another
    /// assembly, or a marker and row number for a type defined in this one.
    /// </summary>
    sealed class OwnTypeNames : ISignatureTypeProvider<string, object?>
    {
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var reference = reader.GetTypeReference(handle);
            var @namespace = reader.GetString(reference.Namespace);
            var name = reader.GetString(reference.Name);
            return @namespace.Length == 0 ? name : $"{@namespace}.{name}";
        }

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
            $"{ownType}{MetadataTokens.GetRowNumber(handle)}";

        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) =>
            typeCode.ToString();

        public string GetGenericInstantiation(string genericType, System.Collections.Immutable.ImmutableArray<string> typeArguments) =>
            genericType;

        public string GetSZArrayType(string elementType) =>
            $"{elementType}[]";

        public string GetArrayType(string elementType, ArrayShape shape) =>
            $"{elementType}[,]";

        public string GetByReferenceType(string elementType) =>
            elementType;

        public string GetPointerType(string elementType) =>
            elementType;

        public string GetPinnedType(string elementType) =>
            elementType;

        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) =>
            unmodifiedType;

        public string GetGenericMethodParameter(object? genericContext, int index) =>
            $"!!{index}";

        public string GetGenericTypeParameter(object? genericContext, int index) =>
            $"!{index}";

        public string GetFunctionPointerType(MethodSignature<string> signature) =>
            "function pointer";
    }
}
