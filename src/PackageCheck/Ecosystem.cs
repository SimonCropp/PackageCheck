namespace PackageCheck;

/// <summary>
/// Where a package comes from. The same id on nuget.org and on npm is two packages with nothing to do
/// with each other.
/// </summary>
public enum Ecosystem
{
    NuGet,
    Npm
}

/// <summary>
/// The words and the comparisons that differ from one ecosystem to the other.
/// </summary>
public static class EcosystemText
{
    // A NuGet id cannot hold a colon or a space, so no NuGet package can be titled as if it were from npm
    const string npmPrefix = "npm: ";

    /// <summary>
    /// The registry, as findings name it.
    /// </summary>
    public static string Registry(this Ecosystem ecosystem)
    {
        if (ecosystem == Ecosystem.Npm)
        {
            return "npm";
        }

        return "nuget.org";
    }

    /// <summary>
    /// What a package goes by wherever packages of both kinds can be listed together.
    /// </summary>
    public static string Title(this Ecosystem ecosystem, string id)
    {
        if (ecosystem == Ecosystem.Npm)
        {
            return $"{npmPrefix}{id}";
        }

        return id;
    }

    public static string Title(this PackageMeasure measure) =>
        measure.Ecosystem.Title(measure.Id);

    /// <summary>
    /// nuget.org takes ids that differ only in case for one package. npm does not: jQuery and jquery are
    /// two packages.
    /// </summary>
    public static StringComparer IdComparer(this Ecosystem ecosystem)
    {
        if (ecosystem == Ecosystem.Npm)
        {
            return StringComparer.Ordinal;
        }

        return StringComparer.OrdinalIgnoreCase;
    }

    /// <summary>
    /// Compares titles the way the ecosystem each belongs to compares ids.
    /// </summary>
    public static IEqualityComparer<string> TitleComparer { get; } = new Titles();

    sealed class Titles :
        IEqualityComparer<string>
    {
        static StringComparer For(string? title)
        {
            if (title != null && title.StartsWith(npmPrefix, StringComparison.Ordinal))
            {
                return StringComparer.Ordinal;
            }

            return StringComparer.OrdinalIgnoreCase;
        }

        public bool Equals(string? left, string? right) =>
            For(left).Equals(left, right) &&
            For(right).Equals(left, right);

        public int GetHashCode(string title) =>
            StringComparer.OrdinalIgnoreCase.GetHashCode(title);
    }
}
