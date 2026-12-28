/// <summary>
/// What a feed's search says about who owns what, held in memory.
/// </summary>
class FakeOwnerSearch :
    IOwnerSearch
{
    readonly Dictionary<string, PackageListing> listings = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> tooMany = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Lists a package with the accounts that own it today.
    /// </summary>
    public FakeOwnerSearch List(string id, params string[] owners)
    {
        listings[id] = new(id, owners, false);
        return this;
    }

    /// <summary>
    /// Lists a package whose prefix the feed has reserved for its owners.
    /// </summary>
    public FakeOwnerSearch Reserve(string id, params string[] owners)
    {
        listings[id] = new(id, owners, true);
        return this;
    }

    /// <summary>
    /// Gives an account more packages than the search will list.
    /// </summary>
    public FakeOwnerSearch TooManyToList(string owner)
    {
        tooMany.Add(owner);
        return this;
    }

    /// <summary>
    /// Everything that was asked, in the order it was asked.
    /// </summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Asked { get; } = new();

    public Task<PackageListing?> FindListing(string id, Cancel cancel = default)
    {
        Asked.Enqueue($"who owns {id}");
        return Task.FromResult(listings.GetValueOrDefault(id));
    }

    public Task<bool?> OwnsWith(string owner, IReadOnlyList<string> others, string except, Cancel cancel = default)
    {
        Asked.Enqueue($"what {owner} owns with {string.Join(", ", others)}, other than {except}");
        var shared = listings
            .Values
            .Where(_ => _.Owners.Contains(owner, StringComparer.OrdinalIgnoreCase))
            .Where(_ => !string.Equals(_.Id, except, StringComparison.OrdinalIgnoreCase))
            .Any(_ => _.Owners.Intersect(others, StringComparer.OrdinalIgnoreCase).Any());
        bool? answer = shared ? true : tooMany.Contains(owner) ? null : false;
        return Task.FromResult(answer);
    }
}
