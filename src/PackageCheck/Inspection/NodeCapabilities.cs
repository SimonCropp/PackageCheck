namespace PackageCheck;

/// <summary>
/// Maps what JavaScript asks its host for onto the capability that gives it: the modules built into Node,
/// and the functions that browsers and Node offer everywhere.
/// </summary>
static class NodeCapabilities
{
    static readonly Dictionary<string, Capability> modules = new(StringComparer.Ordinal)
    {
        ["http"] = Capability.Network,
        ["https"] = Capability.Network,
        ["http2"] = Capability.Network,
        ["net"] = Capability.Network,
        ["tls"] = Capability.Network,
        ["dgram"] = Capability.Network,
        ["dns"] = Capability.Network,
        ["dns/promises"] = Capability.Network,
        ["child_process"] = Capability.Processes,
        ["cluster"] = Capability.Processes,
        ["fs"] = Capability.FileSystem,
        ["fs/promises"] = Capability.FileSystem,
        ["vm"] = Capability.CodeGeneration
    };

    // Those that only ever go by their full name
    static readonly Dictionary<string, Capability> prefixedModules = new(StringComparer.Ordinal)
    {
        ["node:ffi"] = Capability.NativeCalls,
        ["node:sqlite"] = Capability.FileSystem,
        ["bun:ffi"] = Capability.NativeCalls,
        ["bun:sqlite"] = Capability.FileSystem
    };

    // Names no function would be given for any other reason. A bundler renames "require", and these are
    // still recognised when it has.
    static readonly HashSet<string> distinctive =
    [
        with(StringComparer.Ordinal),
        "child_process",
        "http2",
        "dgram",
        "fs/promises",
        "dns/promises"
    ];

    static readonly Dictionary<string, Capability> globals = new(StringComparer.Ordinal)
    {
        ["fetch"] = Capability.Network,
        ["XMLHttpRequest"] = Capability.Network,
        ["WebSocket"] = Capability.Network,
        ["WebSocketStream"] = Capability.Network,
        ["WebTransport"] = Capability.Network,
        ["EventSource"] = Capability.Network,
        ["RTCPeerConnection"] = Capability.Network
    };

    static readonly Dictionary<string, Capability> members = new(StringComparer.Ordinal)
    {
        ["navigator.sendBeacon"] = Capability.Network,
        ["process.dlopen"] = Capability.NativeCalls,
        ["process.binding"] = Capability.NativeCalls,
        ["Bun.connect"] = Capability.Network,
        ["Bun.serve"] = Capability.Network,
        ["Bun.spawn"] = Capability.Processes,
        ["Bun.spawnSync"] = Capability.Processes,
        ["Bun.$"] = Capability.Processes,
        ["Bun.file"] = Capability.FileSystem,
        ["Bun.write"] = Capability.FileSystem,
        ["Deno.connect"] = Capability.Network,
        ["Deno.Command"] = Capability.Processes,
        ["Deno.dlopen"] = Capability.NativeCalls
    };

    /// <summary>
    /// The objects that hold every global function as a member.
    /// </summary>
    public static bool IsGlobalObject(string name) =>
        name is "globalThis" or "window" or "self" or "global";

    /// <param name="name">What is imported: "fs", "node:fs", or something that is no part of Node.</param>
    public static Capability? Module(string name)
    {
        if (prefixedModules.TryGetValue(name, out var prefixed))
        {
            return prefixed;
        }

        if (name.StartsWith("node:", StringComparison.Ordinal))
        {
            name = name[5..];
        }

        if (modules.TryGetValue(name, out var capability))
        {
            return capability;
        }

        return null;
    }

    /// <summary>
    /// Whether a name handed to a function can only be a module being asked for, whatever the function
    /// is called.
    /// </summary>
    public static bool IsUnmistakable(string name) =>
        distinctive.Contains(name) ||
        prefixedModules.ContainsKey(name) ||
        (name.StartsWith("node:", StringComparison.Ordinal) && Module(name) != null);

    /// <summary>
    /// Whether this is one of the lists in the "http" module. They are names and numbers, and taking one
    /// opens no connection.
    /// </summary>
    public static bool IsHttpTable(string? name) =>
        name is "METHODS" or "STATUS_CODES";

    public static Capability? Global(string name)
    {
        if (globals.TryGetValue(name, out var capability))
        {
            return capability;
        }

        return null;
    }

    /// <param name="owner">A global object, such as "process".</param>
    /// <param name="name">What is taken from it.</param>
    public static Capability? Member(string owner, string name)
    {
        if (members.TryGetValue($"{owner}.{name}", out var capability))
        {
            return capability;
        }

        return null;
    }
}
