namespace PackageCheck;

/// <summary>
/// Says which packages differ between two snapshots, and how, in a form short enough for a build log.
/// </summary>
static class SnapshotDiff
{
    public static IReadOnlyList<string> Describe(string? verified, string received)
    {
        var after = Sections(received);
        if (verified == null)
        {
            var count = after.Count(_ => IsPackage(_.Key));
            return [$"{count} {(count == 1 ? "package" : "packages")} measured"];
        }

        var before = Sections(verified);
        var changes = new List<string>();
        foreach (var heading in before.Keys.Union(after.Keys).Order(StringComparer.OrdinalIgnoreCase))
        {
            var had = before.TryGetValue(heading, out var old);
            var has = after.TryGetValue(heading, out var current);
            if (had && !has)
            {
                changes.Add($"{heading}: no longer present");
                continue;
            }

            if (!had && has)
            {
                changes.Add(IsPackage(heading) ? $"{heading}: new ({Summary(current!)})" : $"{heading}: new");
                continue;
            }

            var removed = old!.Except(current!).ToList();
            var added = current!.Except(old!).ToList();
            if (removed.Count == 0 && added.Count == 0)
            {
                continue;
            }

            changes.Add($"{heading}:");
            changes.AddRange(removed.Select(_ => Marked('-', _)));
            changes.AddRange(added.Select(_ => Marked('+', _)));
        }

        return changes;
    }

    // "  - PC101: owner added" becomes "  +   PC101: owner added": the list marker goes, the nesting stays
    static string Marked(char sign, string line)
    {
        var text = line.TrimStart();
        var indent = new string(' ', line.Length - text.Length);
        if (text.StartsWith("- ", StringComparison.Ordinal))
        {
            text = text[2..];
        }

        return $"  {sign} {indent}{text}";
    }

    static bool IsPackage(string heading) =>
        heading != "Publishers trusted";

    // The four answers, as "Pass, Source linked, Active, None"
    static string Summary(List<string> lines) =>
        string.Join(
            ", ",
            lines
                .Where(_ => _.StartsWith("- ", StringComparison.Ordinal))
                .Take(4)
                .Select(_ => _[(_.IndexOf(": ", StringComparison.Ordinal) + 2)..]));

    static Dictionary<string, List<string>> Sections(string text)
    {
        var sections = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        List<string>? lines = null;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                lines = [];
                sections[line[3..].Trim()] = lines;
                continue;
            }

            if (lines != null && line.Trim().Length > 0)
            {
                lines.Add(line.TrimEnd());
            }
        }

        return sections;
    }
}
