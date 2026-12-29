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

    // Each answer's values, with how much attention each calls for. Higher is worse. Unknown is left
    // out: an answer that could not be worked out is neither better nor worse than one that could.
    static readonly Dictionary<string, Dictionary<string, int>> ladders = new(StringComparer.Ordinal)
    {
        ["Release"] = Ladder<ReleaseVerdict>(_ => _.ToString(), _ => (int)_),
        ["Integrity"] = Ladder<IntegrityLevel>(MeasureText.Describe, _ => -(int)_),
        ["Stewardship"] = Ladder<StewardshipState>(MeasureText.Describe, StewardshipRules.Rank),
        ["Exposure"] = Ladder<ExposureLevel>(_ => _.ToString(), _ => (int)_)
    };

    static Dictionary<string, int> Ladder<T>(Func<T, string> describe, Func<T, int> rank)
        where T : struct, Enum =>
        Enum
            .GetValues<T>()
            .Where(_ => describe(_) != "Unknown")
            .ToDictionary(describe, rank, StringComparer.Ordinal);

    /// <summary>
    /// True when the received text differs from the verified text only by findings that have gone away.
    /// Nothing may be new but an answer that is better for it: no finding, no finding reworded, no fact
    /// about a package, and no package come or gone. A difference of that kind leaves nothing to look
    /// at, which is why it is told apart from every other.
    /// </summary>
    public static bool Eased(string verified, string received)
    {
        var before = Sections(verified);
        var after = Sections(received);
        if (before.Count != after.Count ||
            before.Keys.Any(_ => !after.ContainsKey(_)))
        {
            return false;
        }

        var eased = false;
        foreach (var (heading, old) in before)
        {
            var current = after[heading];
            var removed = old.Except(current).ToList();
            var added = current.Except(old).ToList();
            if (removed.Count == 0 && added.Count == 0)
            {
                continue;
            }

            if (!IsPackage(heading) || !Eased(removed, added))
            {
                return false;
            }

            eased = true;
        }

        return eased;
    }

    static bool Eased(List<string> removed, List<string> added)
    {
        // Whatever is new has to be an answer that got better
        foreach (var line in added)
        {
            if (Answer(line) is not { } now ||
                removed.Select(Answer).FirstOrDefault(_ => _?.Label == now.Label) is not { } before ||
                !Better(now, before))
            {
                return false;
            }
        }

        // Whatever is gone has to be a finding, or the answer that one of those replaced
        foreach (var line in removed)
        {
            if (IsFinding(line))
            {
                continue;
            }

            var label = Answer(line)?.Label;
            if (label == null ||
                added.All(_ => Answer(_)?.Label != label))
            {
                return false;
            }
        }

        return true;
    }

    static bool Better((string Label, string Value) now, (string Label, string Value) before)
    {
        var ladder = ladders[now.Label];
        return ladder.TryGetValue(now.Value, out var rank) &&
               ladder.TryGetValue(before.Value, out var rankBefore) &&
               rank < rankBefore;
    }

    // A finding is nested under the answer it belongs to
    static bool IsFinding(string line) =>
        line.StartsWith("  - ", StringComparison.Ordinal);

    // "- Release: Hold" is the answer Release with the value Hold. A fact such as "- License: MIT" is not one.
    static (string Label, string Value)? Answer(string line)
    {
        if (!line.StartsWith("- ", StringComparison.Ordinal))
        {
            return null;
        }

        var separator = line.IndexOf(": ", StringComparison.Ordinal);
        if (separator < 0)
        {
            return null;
        }

        var label = line[2..separator];
        return ladders.ContainsKey(label) ? (label, line[(separator + 2)..]) : null;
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
        !Enum
            .GetValues<Ecosystem>()
            .Select(SnapshotRenderer.PublishersHeading)
            .Contains(heading, StringComparer.Ordinal);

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
        var sections = new Dictionary<string, List<string>>(EcosystemText.TitleComparer);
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
