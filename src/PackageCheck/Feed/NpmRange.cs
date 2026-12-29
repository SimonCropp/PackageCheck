namespace PackageCheck;

/// <summary>
/// The versions that something written the way npm writes ranges takes in: "&gt;=4.0.0 &lt;4.17.21 || 5.x"
/// in an advisory, "^4.17.0" in a package.json. What cannot be read is taken as every version: where a
/// range is not understood it covers more and not less.
/// </summary>
/// <remarks>
/// npm leaves prereleases out of most ranges. Here they are in, so that one inside the span of an advisory
/// is not said to be free of it.
/// </remarks>
sealed partial class NpmRange
{
    [System.Text.RegularExpressions.GeneratedRegex(@"^(?<sign>\^|~>?|<=|>=|<|>|=)?[v=]*(?<major>\d+|[xX*])(?:\.(?<minor>\d+|[xX*]))?(?:\.(?<patch>\d+|[xX*]))?(?<label>-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$")]
    private static partial System.Text.RegularExpressions.Regex Comparator();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=[\^~<>=])\s+")]
    private static partial System.Text.RegularExpressions.Regex SpaceAfterSign();

    [System.Text.RegularExpressions.GeneratedRegex(@"^(\S+)\s+-\s+(\S+)$")]
    private static partial System.Text.RegularExpressions.Regex Between();

    /// <param name="From">The lowest version in the span. Null when it has no lower end.</param>
    /// <param name="Above">Whether the lowest itself is left out.</param>
    /// <param name="To">The highest version in the span. Null when it has no upper end.</param>
    /// <param name="Below">Whether the highest itself is left out.</param>
    sealed record Span(NuGetVersion? From, bool Above, NuGetVersion? To, bool Below)
    {
        public bool Covers(NuGetVersion version) =>
            (From == null || version > From || (!Above && version == From)) &&
            (To == null || version < To || (!Below && version == To));
    }

    static readonly Span all = new(null, false, null, false);

    // Every span in one list has to hold. A version is in the range when that is so of any list.
    readonly List<List<Span>> alternatives = [];

    NpmRange()
    {
    }

    public static NpmRange Parse(string? text)
    {
        var range = new NpmRange();
        foreach (var part in (text ?? "").Split("||"))
        {
            if (ParseAll(part.Trim()) is not { } spans)
            {
                range.alternatives.Clear();
                range.alternatives.Add([all]);
                return range;
            }

            range.alternatives.Add(spans);
        }

        return range;
    }

    static List<Span>? ParseAll(string text)
    {
        var between = Between().Match(text);
        if (between.Success)
        {
            text = $">={between.Groups[1].Value} <={between.Groups[2].Value}";
        }

        var spans = new List<Span>();
        foreach (var word in SpaceAfterSign().Replace(text, "").Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (ParseOne(word) is not { } span)
            {
                return null;
            }

            spans.Add(span);
        }

        // Nothing written is the same as a star
        if (spans.Count == 0)
        {
            spans.Add(all);
        }

        return spans;
    }

    static Span? ParseOne(string word)
    {
        var match = Comparator().Match(word);
        if (!match.Success)
        {
            return null;
        }

        var parts = new List<int>();
        foreach (var name in (string[]) ["major", "minor", "patch"])
        {
            var value = match.Groups[name].Value;
            // The first that is left open leaves everything after it open
            if (value is "" or "x" or "X" or "*")
            {
                break;
            }

            if (!int.TryParse(value, CultureInfo.InvariantCulture, out var number) || number == int.MaxValue)
            {
                return null;
            }

            parts.Add(number);
        }

        if (parts.Count == 0)
        {
            return all;
        }

        var label = parts.Count == 3 ? match.Groups["label"].Value : "";
        if (!NuGetVersion.TryParse($"{string.Join('.', parts.Concat([0, 0]).Take(3))}{label}", out var lowest))
        {
            return null;
        }

        var isExact = parts.Count == 3;
        switch (match.Groups["sign"].Value)
        {
            case "^":
                // The first number that is not zero is the one that must not change
                var kept = parts.FindIndex(_ => _ != 0);
                return new(lowest, false, After(parts, kept < 0 ? parts.Count : kept + 1), true);
            case "~" or "~>":
                return new(lowest, false, After(parts, Math.Min(2, parts.Count)), true);
            case ">=":
                return new(lowest, false, null, false);
            case "<":
                return new(null, false, lowest, true);
            case ">" when isExact:
                return new(lowest, true, null, false);
            case ">":
                return new(After(parts, parts.Count), false, null, false);
            case "<=" when isExact:
                return new(null, false, lowest, false);
            case "<=":
                return new(null, false, After(parts, parts.Count), true);
            default:
                if (isExact)
                {
                    return new(lowest, false, lowest, false);
                }

                return new(lowest, false, After(parts, parts.Count), true);
        }
    }

    // What comes ahead of every version, prereleases included, that differs in the first so many numbers
    static NuGetVersion After(List<int> parts, int count)
    {
        var next = parts
            .Take(count)
            .ToList();
        next[^1]++;
        return NuGetVersion.Parse($"{string.Join('.', next.Concat([0, 0]).Take(3))}-0");
    }

    public bool Covers(NuGetVersion version) =>
        alternatives.Any(_ => _.All(span => span.Covers(version)));
}
