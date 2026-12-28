namespace PackageCheck;

/// <summary>
/// nuget.org's page for a package. None of the feed's APIs says who owns a package that has every
/// version unlisted, and the page does.
/// </summary>
static partial class GalleryPage
{
    [GeneratedRegex("""<ul[^>]*\bowner-list\b[^>]*>(?<owners>.*?)</ul>""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex OwnerList();

    [GeneratedRegex("""href\s*=\s*"/profiles/(?<owner>[^"/?#]+)["/?#]""", RegexOptions.IgnoreCase)]
    private static partial Regex Profile();

    // The address the page gives for itself when it is shared
    [GeneratedRegex("""<meta\s+property\s*=\s*"og:url"\s+content\s*=\s*"[^"]*?/packages/(?<id>[^"/?#]+)["/?#]""", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    /// <summary>
    /// The package id as the page spells it. A page is found however the id is typed, so the spelling
    /// asked for need not be nuget.org's. A page that does not say, or that names some other package,
    /// leaves the spelling that was asked for.
    /// </summary>
    public static string Id(string html, string asked)
    {
        var address = Address().Match(html);
        if (!address.Success)
        {
            return asked;
        }

        var id = Uri.UnescapeDataString(System.Net.WebUtility.HtmlDecode(address.Groups["id"].Value)).Trim();
        return string.Equals(id, asked, StringComparison.OrdinalIgnoreCase) ? id : asked;
    }

    /// <summary>
    /// The owners the page lists. A page with no list of owners is not read as a package with no owners:
    /// it is a page that has changed, and what it says is no longer known.
    /// </summary>
    public static IReadOnlyList<string> Owners(string html)
    {
        var list = OwnerList().Match(html);
        if (!list.Success)
        {
            throw new InvalidDataException("nuget.org's page for a package has no list of owners. The layout of the page may have changed.");
        }

        return Profile()
            .Matches(list.Groups["owners"].Value)
            .Select(_ => Uri.UnescapeDataString(System.Net.WebUtility.HtmlDecode(_.Groups["owner"].Value)).Trim())
            .Where(_ => _.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
