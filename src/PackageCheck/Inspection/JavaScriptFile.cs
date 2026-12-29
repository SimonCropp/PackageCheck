using Acornima;
using Acornima.Ast;

namespace PackageCheck;

/// <summary>
/// What one script does itself, and what it brings in.
/// </summary>
/// <remarks>
/// Only what the script takes from its host counts. A function of its own that happens to be called
/// "fetch" is not the one that uses the network, so names are looked up in the scopes they are used in.
/// </remarks>
sealed class JavaScriptFile
{
    // What a widely used obfuscator calls everything: _0x4f2a1c
    const string obfuscatedPrefix = "_0x";
    const int obfuscatedNames = 10;

    readonly HashSet<Capability> capabilities = [];
    readonly HashSet<string> imports = new(StringComparer.Ordinal);

    readonly HashSet<string> obfuscated = new(StringComparer.Ordinal);

    // Whether the script gets a "require" from Node, and whether it uses one of its own for a name that is
    // not written out. Neither means anything without the other, and they are met in any order.
    bool createsRequire;
    bool usesOwnRequire;

    public IReadOnlySet<Capability> Capabilities => capabilities;

    /// <summary>
    /// Everything imported or required by a name that is written out, as the script spells it.
    /// </summary>
    public IReadOnlySet<string> Imports => imports;

    public bool Obfuscated => obfuscated.Count >= obfuscatedNames;

    /// <summary>
    /// True when the script could not be read, so that nothing is known of what it does.
    /// </summary>
    public bool Unread { get; private init; }

    public static JavaScriptFile Unreadable { get; } = new()
    {
        Unread = true
    };

    sealed class Scope(HashSet<string> names, Scope? outer)
    {
        public bool Has(string name)
        {
            for (var scope = this; scope != null; scope = scope.Outer)
            {
                if (scope.Names.Contains(name))
                {
                    return true;
                }
            }

            return false;
        }

        HashSet<string> Names { get; } = names;

        Scope? Outer { get; } = outer;
    }

    /// <param name="text">The script.</param>
    /// <param name="isModule">
    /// Which of JavaScript's two kinds of file to read it as. The other is tried when that one does not fit.
    /// </param>
    public static JavaScriptFile Read(string text, bool isModule)
    {
        var file = new JavaScriptFile();
        var parser = new Parser(
            new()
            {
                EcmaVersion = EcmaVersion.Latest,
                ExperimentalESFeatures = ExperimentalESFeatures.All,
                AllowHashBang = true,
                AllowReturnOutsideFunction = true,
                AllowAwaitOutsideFunction = true,
                AllowSuperOutsideMethod = true,
                AllowNewTargetOutsideFunction = true,
                CheckPrivateFields = false,
                Tolerant = true,
                OnNode = Remember
            });
        if ((Parse(parser, text, isModule) ?? Parse(parser, text, !isModule)) is not { } program)
        {
            return Unreadable;
        }

        file.Walk(program);
        if (file is {createsRequire: true, usesOwnRequire: true})
        {
            file.capabilities.Add(Capability.AssemblyLoading);
        }

        return file;
    }

    static Program? Parse(Parser parser, string text, bool isModule)
    {
        try
        {
            if (isModule)
            {
                return parser.ParseModule(text);
            }

            return parser.ParseScript(text);
        }
        catch (Exception exception) when (exception is ParseErrorException or InsufficientExecutionStackException)
        {
            return null;
        }
    }

    // The parser knows what each scope declares only while it is reading it
    static void Remember(Node node, in OnNodeContext context)
    {
        if (!context.HasScope)
        {
            return;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var identifier in context.Scope.VarVariables)
        {
            names.Add(identifier.Name);
        }

        foreach (var identifier in context.Scope.LexicalVariables)
        {
            names.Add(identifier.Name);
        }

        foreach (var identifier in context.Scope.Functions)
        {
            names.Add(identifier.Name);
        }

        if (names.Count > 0)
        {
            node.UserData = names;
        }
    }

    // Kept on a list and not on the call stack: generated code nests deeper than a stack goes
    void Walk(Program program)
    {
        var pending = new Stack<(Node Node, Scope? Scope)>();
        pending.Push((program, null));
        while (pending.TryPop(out var next))
        {
            var (node, scope) = next;
            if (node.UserData is HashSet<string> names)
            {
                scope = new(names, scope);
            }

            Visit(
                node,
                scope,
                child =>
                {
                    if (child != null)
                    {
                        pending.Push((child, scope));
                    }
                });
        }
    }

    void Visit(Node node, Scope? scope, Action<Node?> push)
    {
        switch (node)
        {
            case Identifier identifier:
                Name(identifier.Name);
                Reference(identifier.Name, scope);
                return;

            // Nearly every package asks whether this is a production build, and learns nothing else by it
            case MemberExpression member when PropertyName(member) == "NODE_ENV" && IsEnvironment(member.Object):
                return;

            case MemberExpression member when IsHttp(member.Object) && NodeCapabilities.IsHttpTable(PropertyName(member)):
                return;

            case MemberExpression member:
                push(member.Object);
                if (member.Computed)
                {
                    push(member.Property);
                }

                Member(member, scope);
                return;

            // The name of a property is not a use of a variable with that name
            case Property property:
                if (property.Computed)
                {
                    push(property.Key);
                }

                push(property.Value);
                return;

            case IFunction function:
                Name((function.Id as Identifier)?.Name);
                foreach (var parameter in function.Params)
                {
                    push(parameter);
                }

                push((Node) function.Body);
                return;

            case ClassExpression expression:
                push(expression.SuperClass);
                push(expression.Body);
                return;

            case Acornima.Ast.MethodDefinition method:
                if (method.Computed)
                {
                    push(method.Key);
                }

                push(method.Value);
                return;

            case Acornima.Ast.PropertyDefinition definition:
                if (definition.Computed)
                {
                    push(definition.Key);
                }

                push(definition.Value);
                return;

            // const { STATUS_CODES } = require("http")
            case VariableDeclarator {Id: ObjectPattern {Properties.Count: > 0} tables, Init: { } http} when
                IsHttp(http) &&
                tables.Properties.All(_ => _ is Property {Computed: false, Key: Identifier key} && NodeCapabilities.IsHttpTable(key.Name)):
                return;

            // const { env } = process
            case VariableDeclarator {Id: ObjectPattern pattern, Init: { } from} declarator:
                Destructure(pattern, from, scope);
                push(declarator.Id);
                push(from);
                return;

            case LabeledStatement labeled:
                push(labeled.Body);
                return;

            case BreakStatement or ContinueStatement or MetaProperty:
                return;

            // Asking whether something is there is not using it
            case UnaryExpression {Operator: Operator.TypeOf, Argument: Identifier}:
                return;

            case ImportDeclaration {Source.Value: "http" or "node:http", Specifiers.Count: > 0} declaration when
                declaration.Specifiers.All(_ => _ is ImportSpecifier {Imported: Identifier table} && NodeCapabilities.IsHttpTable(table.Name)):
                return;

            case ImportDeclaration declaration:
                Import(declaration.Source.Value);
                ReadSpecifiers(declaration);
                return;

            case ExportAllDeclaration all:
                Import(all.Source.Value);
                return;

            case ExportNamedDeclaration {Source: { } source}:
                Import(source.Value);
                return;

            case ExportNamedDeclaration named:
                push(named.Declaration);
                return;

            case ImportExpression import:
                Load(import.Source, true, scope);
                push(import.Source);
                push(import.Options);
                return;

            case CallExpression call:
                Call(call.Callee, call.Arguments, scope);
                break;

            case NewExpression created:
                Generate(created.Callee, created.Arguments, scope);
                break;
        }

        foreach (var child in node.ChildNodes)
        {
            push(child);
        }
    }

    void Name(string? name)
    {
        if (name != null &&
            obfuscated.Count < obfuscatedNames &&
            name.Length > obfuscatedPrefix.Length + 3 &&
            name.StartsWith(obfuscatedPrefix, StringComparison.Ordinal) &&
            name.AsSpan(obfuscatedPrefix.Length).IndexOfAnyExcept(hexadecimal) < 0)
        {
            obfuscated.Add(name);
        }
    }

    static readonly System.Buffers.SearchValues<char> hexadecimal = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    static bool IsHost(string name, Scope? scope) =>
        scope?.Has(name) != true;

    void Add(Capability? capability)
    {
        if (capability is { } found)
        {
            capabilities.Add(found);
        }
    }

    void Reference(string name, Scope? scope)
    {
        if (NodeCapabilities.Global(name) is { } capability && IsHost(name, scope))
        {
            capabilities.Add(capability);
        }
    }

    void Member(MemberExpression member, Scope? scope)
    {
        if (PropertyName(member) is not { } name)
        {
            return;
        }

        if (member.Object is Identifier {Name: var owner} && IsHost(owner, scope))
        {
            if (NodeCapabilities.IsGlobalObject(owner))
            {
                Add(NodeCapabilities.Global(name));
            }

            Add(NodeCapabilities.Member(owner, name));
        }

        if (IsEnvironment(member))
        {
            capabilities.Add(Capability.EnvironmentVariables);
        }
    }

    static bool IsEnvironment(Node node) =>
        node is MemberExpression member &&
        PropertyName(member) == "env" &&
        IsProcess(member.Object);

    void Destructure(ObjectPattern pattern, Expression from, Scope? scope)
    {
        var isProcess = IsProcess(from);
        var isGlobal = from is Identifier {Name: var name} &&
                       NodeCapabilities.IsGlobalObject(name) &&
                       IsHost(name, scope);
        if (!isProcess && !isGlobal)
        {
            return;
        }

        foreach (var taken in pattern.Properties.OfType<Property>().Select(_ => _.Key).OfType<Identifier>())
        {
            if (isGlobal)
            {
                Add(NodeCapabilities.Global(taken.Name));
            }
            else if (taken.Name == "env")
            {
                capabilities.Add(Capability.EnvironmentVariables);
            }
        }
    }

    // Imported or not, nothing else goes by this name
    static bool IsProcess(Node node) =>
        node is Identifier {Name: "process"} ||
        (node is CallExpression {Callee: Identifier {Name: "require"}, Arguments: {Count: 1} arguments} &&
         Constant(arguments[0]) is "process" or "node:process") ||
        (node is MemberExpression {Object: Identifier {Name: var owner}} member &&
         NodeCapabilities.IsGlobalObject(owner) &&
         PropertyName(member) == "process");

    static bool IsHttp(Node node) =>
        node is CallExpression {Callee: Identifier, Arguments: {Count: 1} arguments} &&
        Constant(arguments[0]) is "http" or "node:http";

    static string? PropertyName(MemberExpression member)
    {
        if (member.Computed)
        {
            return Constant(member.Property);
        }

        return (member.Property as Identifier)?.Name;
    }

    void Import(string name)
    {
        // "module" is where a script that has no "require" of its own gets one
        if (name is "module" or "node:module")
        {
            createsRequire = true;
        }

        if (name.EndsWith(".node", StringComparison.OrdinalIgnoreCase))
        {
            capabilities.Add(Capability.NativeCalls);
        }

        Add(NodeCapabilities.Module(name));
        imports.Add(name);
    }

    // import { env } from "node:process"
    void ReadSpecifiers(ImportDeclaration declaration)
    {
        if (declaration.Source.Value is not ("process" or "node:process"))
        {
            return;
        }

        foreach (var specifier in declaration.Specifiers)
        {
            if (specifier is ImportSpecifier {Imported: Identifier {Name: "env"}})
            {
                capabilities.Add(Capability.EnvironmentVariables);
            }
        }
    }

    void Call(Node callee, in NodeList<Expression> arguments, Scope? scope)
    {
        Generate(callee, arguments, scope);
        if (arguments.Count == 0)
        {
            return;
        }

        var argument = arguments[0];
        switch (callee)
        {
            // A bundler wraps "require" and gives the wrapper a name of its own: __require, nodeRequire
            case Identifier {Name: var name} when name != "createRequire" && name.Contains("require", StringComparison.OrdinalIgnoreCase):
                var isHost = IsHost(name, scope);
                usesOwnRequire |= !isHost &&
                                  name.Trim('_', '$') is "require" or "nodeRequire" &&
                                  Constant(argument) == null &&
                                  Beside(argument, scope) == null;
                Load(argument, name == "require" && isHost, scope);
                return;

            // module.require("fs"), and process.getBuiltinModule("fs")
            case MemberExpression member when PropertyName(member) is "require" or "getBuiltinModule":
                Load(argument, true, scope);
                return;

            // createRequire(import.meta.url)("fs")
            case CallExpression {Callee: Identifier {Name: "createRequire"}}:
                Load(argument, true, scope);
                return;
        }

        if (arguments.Count == 1 && Constant(argument) is { } text && NodeCapabilities.IsUnmistakable(text))
        {
            Import(text);
        }
    }

    // Code made from text. Asking for the global object this way is an old and common way to find it, and
    // makes nothing.
    void Generate(Node callee, in NodeList<Expression> arguments, Scope? scope)
    {
        if (callee is not Identifier {Name: "eval" or "Function"} made || !IsHost(made.Name, scope))
        {
            return;
        }

        if (arguments.Count == 1 && Constant(arguments[0])?.Trim(' ', ';', '(', ')') is "return this" or "return globalThis")
        {
            return;
        }

        capabilities.Add(Capability.CodeGeneration);
    }

    /// <param name="source">What is being asked for.</param>
    /// <param name="counts">
    /// Whether asking for something that is not written out is the host's way of loading a module, and
    /// not some function of the script's own.
    /// </param>
    /// <param name="scope">Where it is asked for.</param>
    void Load(Node source, bool counts, Scope? scope)
    {
        if (Constant(source) is { } name)
        {
            Import(name);
        }
        else if (Beside(source, scope) is { } path)
        {
            Import(path);
        }
        else if (counts)
        {
            capabilities.Add(Capability.AssemblyLoading);
        }
    }

    // __dirname + "/lib", `${__dirname}/lib`, and path.join(__dirname, "lib")
    static string? Beside(Node node, Scope? scope)
    {
        static bool IsHere(Node node, Scope? scope) =>
            node is Identifier {Name: "__dirname"} && IsHost("__dirname", scope);

        switch (node)
        {
            case BinaryExpression {Operator: Operator.Addition} sum when IsHere(sum.Left, scope) && Constant(sum.Right) is { } after:
                return $"./{after.TrimStart('/')}";

            case TemplateLiteral {Expressions: {Count: 1} holes} template when IsHere(holes[0], scope) && template.Quasis[0].Value.Cooked == "":
                return $"./{template.Quasis[1].Value.Cooked?.TrimStart('/')}";

            case CallExpression {Callee: MemberExpression member} call when
                PropertyName(member) is "join" or "resolve" &&
                call.Arguments.Count > 1 &&
                IsHere(call.Arguments[0], scope):
                var parts = call
                    .Arguments
                    .Skip(1)
                    .Select(_ => Constant(_))
                    .ToList();
                if (parts.Contains(null))
                {
                    return null;
                }

                return $"./{string.Join('/', parts)}";
        }

        return null;
    }

    /// <summary>
    /// The text an expression always comes to. A name cut in pieces ("child_" + "process") is still a name.
    /// </summary>
    static string? Constant(Node node, int depth = 0)
    {
        switch (node)
        {
            case StringLiteral literal:
                return literal.Value;

            case TemplateLiteral {Expressions.Count: 0} template:
                return template.Quasis[0].Value.Cooked;

            case BinaryExpression {Operator: Operator.Addition} sum when depth < 50:
                if (Constant(sum.Left, depth + 1) is { } left && Constant(sum.Right, depth + 1) is { } right)
                {
                    return left + right;
                }

                return null;
        }

        return null;
    }
}
