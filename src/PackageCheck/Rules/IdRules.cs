namespace PackageCheck;

/// <summary>
/// Judges a package id on its spelling alone. An id that mixes Latin letters with look-alike letters from
/// another alphabet reads as some other package's id, and has no other reason to be spelled that way.
/// </summary>
static class IdRules
{
    public static Finding? Evaluate(string id)
    {
        var alphabets = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var rune in id.EnumerateRunes())
        {
            if (Rune.IsLetter(rune) && AlphabetOf(rune.Value) is { } alphabet)
            {
                alphabets.Add(alphabet);
            }
        }

        if (alphabets.Count < 2 || !alphabets.Contains(latin))
        {
            return null;
        }

        return new("PC107", $"the id mixes {string.Join(" and ", alphabets)} letters, which lets it pass for another package's id");
    }

    const string latin = "Latin";

    // Only the alphabets with letters that pass for Latin ones. An id in Chinese with a Latin suffix is
    // not trying to look like anything.
    static string? AlphabetOf(int value) =>
        value switch
        {
            >= 0x0041 and <= 0x024F => latin,
            >= 0x1E00 and <= 0x1EFF => latin,
            >= 0x0370 and <= 0x03FF => "Greek",
            >= 0x1F00 and <= 0x1FFF => "Greek",
            >= 0x0400 and <= 0x052F => "Cyrillic",
            >= 0x1C80 and <= 0x1C8F => "Cyrillic",
            >= 0x2DE0 and <= 0x2DFF => "Cyrillic",
            >= 0xA640 and <= 0xA69F => "Cyrillic",
            >= 0x0530 and <= 0x058F => "Armenian",
            _ => null
        };
}
