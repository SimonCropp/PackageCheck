using YamlDotNet.RepresentationModel;

namespace PackageCheck;

/// <summary>
/// Reads values out of YAML where anything may be missing, or be something other than what is expected.
/// </summary>
static class Yaml
{
    public static IReadOnlyList<YamlMappingNode> Read(string text)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(text));
        return stream
            .Documents
            .Select(_ => _.RootNode)
            .OfType<YamlMappingNode>()
            .ToList();
    }

    public static YamlNode? Get(YamlMappingNode node, string name)
    {
        if (node.Children.TryGetValue(new YamlScalarNode(name), out var value))
        {
            return value;
        }

        return null;
    }

    public static string? Text(YamlNode? node, string name)
    {
        if (node is YamlMappingNode mapping)
        {
            return (Get(mapping, name) as YamlScalarNode)?.Value;
        }

        return null;
    }

    /// <summary>
    /// The entries of a mapping inside this one. None when there is no such mapping.
    /// </summary>
    public static IEnumerable<(string Key, YamlNode Value)> Entries(YamlNode? node, string name)
    {
        if (node is not YamlMappingNode mapping || Get(mapping, name) is not YamlMappingNode found)
        {
            return [];
        }

        return Entries(found);
    }

    public static IEnumerable<(string Key, YamlNode Value)> Entries(YamlMappingNode node) =>
        node
            .Children
            .Where(_ => _.Key is YamlScalarNode {Value: not null})
            .Select(_ => (((YamlScalarNode) _.Key).Value!, _.Value));
}
