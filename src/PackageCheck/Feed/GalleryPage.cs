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
