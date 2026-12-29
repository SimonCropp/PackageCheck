namespace PackageCheck;

/// <summary>
/// Text that whoever published a package was free to write. It ends up in a snapshot, which is read line
/// by line, so a line break in it could pass for a section or an answer of its own.
/// </summary>
static class PlainText
{
    const int limit = 200;

    /// <summary>
    /// The text on one line and cut to a length worth reading. Null when there is none.
    /// </summary>
    public static string? OneLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var builder = new StringBuilder();
        foreach (var character in text)
        {
            if (!char.IsWhiteSpace(character) && !char.IsControl(character))
            {
                builder.Append(character);
            }
            else if (builder.Length > 0 && builder[^1] != ' ')
            {
                builder.Append(' ');
            }
        }

        var line = builder.ToString().TrimEnd();
        if (line.Length == 0)
        {
            return null;
        }

        if (line.Length <= limit)
        {
            return line;
        }

        return $"{line[..limit].TrimEnd()}...";
    }
}
