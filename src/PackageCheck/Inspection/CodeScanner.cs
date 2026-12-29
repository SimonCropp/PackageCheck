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
/// <para>
/// An assembly can be made to stop whoever reads it, with types nested in a ring, for one. Running out of
/// stack ends the process and cannot be caught, so nothing here calls itself to follow what an assembly says.
/// </para>
/// </remarks>
sealed class CodeScanner
{
    static readonly OperandType[] oneByte = OperandTable(false);
    static readonly OperandType[] twoByte = OperandTable(true);

    readonly PEReader portableExecutable;
    readonly MetadataReader reader;
    readonly Dictionary<TypeDefinitionHandle, bool> visible = [];
    readonly HashSet<TypeDefinitionHandle> live = [];
    readonly HashSet<MethodDefinitionHandle> reached = [];
    readonly Queue<MethodDefinitionHandle> pending = new();
    readonly HashSet<Capability> capabilities = [];

    CodeScanner(PEReader portableExecutable, MetadataReader reader)
    {
        this.portableExecutable = portableExecutable;
        this.reader = reader;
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
        foreach (var handle in reader.MemberReferences)
        {
            if (Match(reader, reader.GetMemberReference(handle)) is { } capability)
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
            var isVisible = IsVisible(handle);
            if (isVisible)
            {
                MarkLive(handle);
            }

            foreach (var methodHandle in type.GetMethods())
            {
                var method = reader.GetMethodDefinition(methodHandle);
                var access = method.Attributes & MethodAttributes.MemberAccessMask;
                var callable = isVisible && access is MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem;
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

    // A nested type is as visible as the type around it. Each answer is kept, so that types nested deeply
    // are not walked again from each one.
    bool IsVisible(TypeDefinitionHandle handle)
    {
        var walked = new List<TypeDefinitionHandle>();
        bool result;
        while (!visible.TryGetValue(handle, out result))
        {
            walked.Add(handle);
            if (walked.Count > reader.TypeDefinitions.Count)
            {
                throw new BadImageFormatException("A type is nested inside itself.");
            }

            var type = reader.GetTypeDefinition(handle);
            var access = type.Attributes & TypeAttributes.VisibilityMask;
            if (access is not (TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem))
            {
                result = access == TypeAttributes.Public;
                break;
            }

            handle = type.GetDeclaringType();
        }

        foreach (var type in walked)
        {
            visible[type] = result;
        }

        return result;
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
        while (live.Add(handle))
        {
            var type = reader.GetTypeDefinition(handle);
            foreach (var methodHandle in type.GetMethods())
            {
                if ((reader.GetMethodDefinition(methodHandle).Attributes & MethodAttributes.Virtual) != 0)
                {
                    Reach(methodHandle);
                }
            }

            // Virtual methods a live type inherits from a base in this assembly can be called on it too.
            // Having no base, as an interface has none, is also told as a type definition: one that is nil.
            if (type.BaseType.IsNil ||
                type.BaseType.Kind != HandleKind.TypeDefinition)
            {
                return;
            }

            handle = (TypeDefinitionHandle) type.BaseType;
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
                    if (targets < 0 || targets > code.RemainingBytes / 4)
                    {
                        throw new BadImageFormatException("A switch has more targets than there is code, or fewer than none.");
                    }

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
        // A generic method with its type arguments given. What it names is always the method itself.
        if (handle.Kind == HandleKind.MethodSpecification)
        {
            handle = reader.GetMethodSpecification((MethodSpecificationHandle) handle).Method;
        }

        switch (handle.Kind)
        {
            case HandleKind.MethodDefinition:
                Reach((MethodDefinitionHandle) handle);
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
        var parent = ParentType(reader, member.Parent);
        if (parent.Kind != HandleKind.TypeDefinition)
        {
            if (Match(reader, member) is { } capability)
            {
                capabilities.Add(capability);
            }

            return;
        }

        // A member of a generic type defined here is named through the instantiation, not directly.
        // Every method of that name on the type is taken as reached.
        var memberName = reader.GetString(member.Name);
        foreach (var methodHandle in reader.GetTypeDefinition((TypeDefinitionHandle) parent).GetMethods())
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

    static Capability? Match(MetadataReader reader, MemberReference member)
    {
        try
        {
            var parent = ParentType(reader, member.Parent);
            if (parent.Kind != HandleKind.TypeReference)
            {
                return null;
            }

            var type = reader.GetTypeReference((TypeReferenceHandle) parent);
            var name = reader.GetString(type.Name);
            if (!type.Namespace.IsNil)
            {
                name = $"{reader.GetString(type.Namespace)}.{name}";
            }

            return CapabilityRules.Match(name, reader.GetString(member.Name));
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// The type a member belongs to. An instantiation of a generic type is a signature, which comes down
    /// to the type it is built on. Nil when that is not a type with a name, such as an array.
    /// </summary>
    static EntityHandle ParentType(MetadataReader reader, EntityHandle parent)
    {
        if (parent.Kind != HandleKind.TypeSpecification)
        {
            return parent;
        }

        // SignatureDecoder calls itself for each layer of a signature, and an assembly says how many there are
        var signature = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle) parent).Signature);
        while (true)
        {
            switch (signature.ReadSignatureTypeCode())
            {
                case SignatureTypeCode.GenericTypeInstance or SignatureTypeCode.ByReference or SignatureTypeCode.Pointer or SignatureTypeCode.Pinned:
                    break;
                case SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier:
                    signature.ReadTypeHandle();
                    break;
                case SignatureTypeCode.TypeHandle:
                    return signature.ReadTypeHandle();
                default:
                    return default;
            }
        }
    }
}
