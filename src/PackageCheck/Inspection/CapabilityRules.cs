namespace PackageCheck;

/// <summary>
/// Maps a call to a framework member onto the capability it gives the caller. Only calls count: naming a
/// type in a signature, as a reference assembly does, gives no capability.
/// </summary>
static class CapabilityRules
{
    // A null member set means any member of the type
    static readonly Dictionary<string, (Capability Capability, HashSet<string>? Members)> types = new(StringComparer.Ordinal)
    {
        ["System.Net.Http.HttpClient"] = (Capability.Network, null),
        ["System.Net.Http.HttpMessageInvoker"] = (Capability.Network, null),
        ["System.Net.Http.HttpClientHandler"] = (Capability.Network, null),
        ["System.Net.Http.SocketsHttpHandler"] = (Capability.Network, null),
        ["System.Net.WebClient"] = (Capability.Network, null),
        ["System.Net.WebRequest"] = (Capability.Network, null),
        ["System.Net.HttpWebRequest"] = (Capability.Network, null),
        ["System.Net.FtpWebRequest"] = (Capability.Network, null),
        ["System.Net.HttpListener"] = (Capability.Network, null),
        ["System.Net.Dns"] = (Capability.Network, null),
        ["System.Net.Sockets.Socket"] = (Capability.Network, null),
        ["System.Net.Sockets.TcpClient"] = (Capability.Network, null),
        ["System.Net.Sockets.TcpListener"] = (Capability.Network, null),
        ["System.Net.Sockets.UdpClient"] = (Capability.Network, null),
        ["System.Net.WebSockets.ClientWebSocket"] = (Capability.Network, null),
        ["System.Net.Mail.SmtpClient"] = (Capability.Network, null),
        ["System.Net.NetworkInformation.Ping"] = (Capability.Network, null),
        ["System.Net.Quic.QuicConnection"] = (Capability.Network, null),

        ["System.Diagnostics.Process"] = (Capability.Processes, ["Start"]),

        ["System.Reflection.Assembly"] = (Capability.AssemblyLoading, ["Load", "LoadFrom", "LoadFile", "UnsafeLoadFrom", "LoadWithPartialName"]),
        ["System.Runtime.Loader.AssemblyLoadContext"] = (Capability.AssemblyLoading, ["LoadFromAssemblyPath", "LoadFromStream", "LoadFromNativeImagePath"]),
        ["System.AppDomain"] = (Capability.AssemblyLoading, ["Load", "ExecuteAssembly", "ExecuteAssemblyByName"]),
        ["System.Activator"] = (Capability.AssemblyLoading, ["CreateInstanceFrom"]),

        ["System.Reflection.Emit.AssemblyBuilder"] = (Capability.CodeGeneration, null),
        ["System.Reflection.Emit.ModuleBuilder"] = (Capability.CodeGeneration, null),
        ["System.Reflection.Emit.TypeBuilder"] = (Capability.CodeGeneration, null),
        ["System.Reflection.Emit.MethodBuilder"] = (Capability.CodeGeneration, null),
        ["System.Reflection.Emit.DynamicMethod"] = (Capability.CodeGeneration, null),
        ["System.Reflection.Emit.ILGenerator"] = (Capability.CodeGeneration, null),
        ["System.Linq.Expressions.LambdaExpression"] = (Capability.CodeGeneration, ["Compile"]),
        ["System.Linq.Expressions.Expression`1"] = (Capability.CodeGeneration, ["Compile"]),
        ["Microsoft.CSharp.CSharpCodeProvider"] = (Capability.CodeGeneration, null),
        ["System.CodeDom.Compiler.CodeDomProvider"] = (Capability.CodeGeneration, null),
        ["Microsoft.CodeAnalysis.CSharp.Scripting.CSharpScript"] = (Capability.CodeGeneration, null),

        ["System.Runtime.InteropServices.NativeLibrary"] = (Capability.NativeCalls, ["Load", "TryLoad"]),
        ["System.Runtime.InteropServices.Marshal"] = (Capability.NativeCalls, ["GetDelegateForFunctionPointer"]),

        ["System.IO.File"] = (Capability.FileSystem, null),
        ["System.IO.Directory"] = (Capability.FileSystem, null),
        ["System.IO.FileInfo"] = (Capability.FileSystem, null),
        ["System.IO.DirectoryInfo"] = (Capability.FileSystem, null),
        ["System.IO.FileStream"] = (Capability.FileSystem, [".ctor"]),
        ["System.IO.FileSystemWatcher"] = (Capability.FileSystem, null),
        ["System.IO.Compression.ZipFile"] = (Capability.FileSystem, null),

        ["System.Environment"] = (Capability.EnvironmentVariables, ["GetEnvironmentVariable", "GetEnvironmentVariables", "SetEnvironmentVariable", "ExpandEnvironmentVariables"]),

        ["Microsoft.Win32.Registry"] = (Capability.Registry, null),
        ["Microsoft.Win32.RegistryKey"] = (Capability.Registry, null)
    };

    public static Capability? Match(string type, string member)
    {
        if (!types.TryGetValue(type, out var rule))
        {
            return null;
        }

        if (rule.Members == null || rule.Members.Contains(member))
        {
            return rule.Capability;
        }

        return null;
    }

    /// <summary>
    /// What code that runs without the package being used is called: while a project builds, or as npm
    /// installs it.
    /// </summary>
    public static string BuildTime(Ecosystem ecosystem)
    {
        if (ecosystem == Ecosystem.Npm)
        {
            return "install-time code";
        }

        return "build-time code";
    }

    /// <summary>
    /// What starts that code.
    /// </summary>
    public static string BuildFiles(Ecosystem ecosystem)
    {
        if (ecosystem == Ecosystem.Npm)
        {
            return "install commands";
        }

        return "build files";
    }

    /// <summary>
    /// That code itself.
    /// </summary>
    public static string Tools(Ecosystem ecosystem)
    {
        if (ecosystem == Ecosystem.Npm)
        {
            return "install scripts";
        }

        return "tools and build code";
    }

    public static string Describe(Capability capability, Ecosystem ecosystem = Ecosystem.NuGet) =>
        capability switch
        {
            // JavaScript has no assemblies. What stands out is loading something whose name is not
            // written anywhere it can be read.
            Capability.AssemblyLoading when ecosystem == Ecosystem.Npm => "load modules by names worked out at run time",
            Capability.CodeGeneration when ecosystem == Ecosystem.Npm => "run code it makes out of text",
            Capability.Network => "use the network",
            Capability.Processes => "start processes",
            Capability.AssemblyLoading => "load assemblies",
            Capability.CodeGeneration => "generate code",
            Capability.NativeCalls => "call native code",
            Capability.FileSystem => "use the file system",
            Capability.EnvironmentVariables => "read environment variables",
            Capability.Registry => "use the registry",
            _ => capability.ToString()
        };
}
