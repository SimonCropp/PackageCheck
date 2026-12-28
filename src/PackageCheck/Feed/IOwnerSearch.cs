namespace PackageCheck;

/// <summary>
/// What a feed's search says about who owns what today. The owners written into a package when it was
/// published say who owned that package then. This says what else those accounts have, and which ids
/// the feed takes to be theirs.
/// </summary>
public interface IOwnerSearch
{
    /// <summary>
    /// The package as the search lists it. Null when the search does not list it, which is also what
    /// it does with a package whose versions are all unlisted.
    /// </summary>
    Task<PackageListing?> FindListing(string id, Cancel cancel = default);

    /// <summary>
    /// Whether an account owns a package together with any of the others, not counting one package.
    /// Null when the account has more packages than the search will list and none of those it did list
    /// is shared, so that there is no telling.
    /// </summary>
    /// <param name="owner">The account.</param>
    /// <param name="others">The accounts it may own something with.</param>
    /// <param name="except">The package that is not counted.</param>
    /// <param name="cancel">Stops the search.</param>
    Task<bool?> OwnsWith(string owner, IReadOnlyList<string> others, string except, Cancel cancel = default);
}

/// <param name="Id">The id as the feed spells it.</param>
/// <param name="Owners">Who owns the package today.</param>
/// <param name="PrefixReserved">
/// Whether the feed has reserved the start of the id for one of those owners. nuget.org shows this as a
/// tick beside the id.
/// </param>
public record PackageListing(string Id, IReadOnlyList<string> Owners, bool PrefixReserved);
