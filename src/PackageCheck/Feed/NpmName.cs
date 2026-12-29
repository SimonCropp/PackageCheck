namespace PackageCheck;

/// <summary>
/// The name of an npm package: "name", or "@scope/name" for one that belongs to an account or an
/// organization.
/// </summary>
static partial class NpmName
{
    const int longestFileName = 100;

    // Names registered before npm tightened its rules hold capitals and other marks, so this keeps out
    // only what would change which address is asked for
    [System.Text.RegularExpressions.GeneratedRegex(@"^(@[^/\\@:%?#\s\p{C}]+/)?[^/\\@:%?#\s\p{C}]+$")]
    private static partial System.Text.RegularExpressions.Regex Shape();

    public static bool IsValid(string name) =>
        name.Length <= 214 &&
        Shape().IsMatch(name) &&
        name
            .Split('/')
            .All(_ => _ is not ("." or ".." or "@." or "@.."));

    /// <summary>
    /// The name as one segment of an address: npm takes the slash after a scope only when it is escaped.
    /// </summary>
    public static string Escape(string name)
    {
        var slash = name.IndexOf('/');
        if (slash < 0)
        {
            return Uri.EscapeDataString(name);
        }

        return $"@{Uri.EscapeDataString(name[1..slash])}%2f{Uri.EscapeDataString(name[(slash + 1)..])}";
    }

    /// <summary>
    /// A file name that no other name shares, on a file system that ignores case as well as on one that
    /// does not: "jQuery" becomes "j!query".
    /// </summary>
    public static string FileName(string name)
    {
        var builder = new StringBuilder();
        foreach (var character in name)
        {
            if (char.IsAsciiLetterUpper(character))
            {
                builder.Append('!');
                builder.Append(char.ToLowerInvariant(character));
            }
            else if (char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character is '.' or '-' or '_' or '@')
            {
                builder.Append(character);
            }
            else
            {
                builder.Append($"%{(int) character:x4}");
            }
        }

        // A name and a version can each be longer than a file system allows, so the rest is hashed
        if (builder.Length <= longestFileName)
        {
            return builder.ToString();
        }

        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name)));
        return $"{builder.ToString(0, longestFileName / 2)}~{hash[..32]}";
    }
}
