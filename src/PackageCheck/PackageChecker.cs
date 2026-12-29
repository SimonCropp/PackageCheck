namespace PackageCheck;

/// <summary>
/// Produces the measure of a package version. Safe to call from many threads: each version is read and
/// each measure is worked out once, however many callers ask.
/// </summary>
/// <param name="feed">Where packages come from.</param>
/// <param name="cache">Keeps what is read from each version. Null to read every time.</param>
/// <param name="time">The clock. Null for the system clock.</param>
/// <param name="host">
/// Asked whether the source a package names is there. Null to take the package's word for it.
/// </param>
/// <param name="malware">
/// Packages reported as malicious. One that is named there is not read. Null to look nothing up.
/// </param>
/// <param name="malwareOwners">
/// Who owns the packages reported as malicious. A package that shares an owner with one of them is
/// held. Null to look nothing up.
/// </param>
/// <param name="ownerSearch">
/// Asked who owns the packages an id starts with, and what else an added owner owns. Null to look
/// nothing up.
/// </param>
public class PackageChecker(
    IPackageFeed feed,
    FactsCache? cache = null,
    TimeProvider? time = null,
    ISourceHost? host = null,
    IMalwareList? malware = null,
    IMalwareOwners? malwareOwners = null,
    IOwnerSearch? ownerSearch = null)
{
    readonly TimeProvider time = time ?? TimeProvider.System;
    readonly Ecosystem ecosystem = feed.Ecosystem;
    readonly StringComparer ids = feed.Ecosystem.IdComparer();
    readonly ConcurrentDictionary<string, Lazy<Task<PackageFacts?>>> facts = new(feed.Ecosystem.IdComparer());
    readonly ConcurrentDictionary<string, Lazy<Task<PackageMeasure>>> measures = new(feed.Ecosystem.IdComparer());

    /// <summary>
    /// The same as asking by id and version, except for a package that does not come from the feed. The
    /// feed can then say nothing about it, unless the file it has under that name is the same one.
    /// </summary>
    public async Task<PackageMeasure> Check(UsedPackage package, Cancel cancel = default)
    {
        if (package.Source == null ||
            (package.Hash != null && await feed.HasFile(package.Id, package.Version, package.Hash, cancel)))
        {
            return await Check(package.Id, package.Version, cancel);
        }

        Finding[] elsewhere = [new("PC002", $"the package comes from {package.Source} and not from {ecosystem.Registry()}, so it was not measured")];
        return new(
            package.Id,
            package.Version,
            new(ReleaseVerdict.Unknown, null, elsewhere),
            new(IntegrityLevel.Unknown, elsewhere),
            new(StewardshipState.Unknown, elsewhere),
            new(ExposureLevel.Unknown, elsewhere))
        {
            Ecosystem = ecosystem
        };
    }

    public Task<PackageMeasure> Check(string id, string version, Cancel cancel = default)
    {
        var normalized = NuGetVersion.Parse(version).ToNormalizedString();
        return measures.GetOrAdd($"{id}/{normalized}", _ => new(() => Measure(id, normalized, cancel))).Value;
    }

    Finding[] NotOnFeed() =>
        [new("PC001", $"the package is not on {ecosystem.Registry()}")];

    async Task<PackageMeasure> Measure(string id, string version, Cancel cancel)
    {
        var versions = await feed.GetVersions(id, cancel);
        var listed = malware == null ? [] : await malware.GetReports(id, cancel);
        // A report that has been set aside decides nothing. It is carried along only to be written down.
        var reports = listed
            .Where(_ => !_.SetAside)
            .ToList();
        var setAside = listed
            .Where(_ => _.SetAside)
            .ToList();
        var naming = reports
            .Where(_ => _.Covers(version))
            .ToList();
        if (naming.Count > 0)
        {
            return Malicious(version, versions, naming, true);
        }

        // A registry deletes a package outright for little else. One that is gone and has reports against
        // it is taken as malicious, whichever of its versions the reports go on to name.
        if (versions.Count == 0 && reports.Count > 0)
        {
            return Malicious(version, versions, reports, false);
        }

        var currentFacts = await GetFacts(id, version, cancel);
        var integrity = IntegrityRules.Evaluate(currentFacts, await CheckSource(currentFacts, cancel));
        var name = currentFacts?.Id ?? id;
        if (versions.Count == 0)
        {
            var notOnFeed = NotOnFeed();
            List<Finding> findings = [.. notOnFeed];
            if (setAside.Count > 0)
            {
                findings.Insert(0, MalwareRules.SetAside(setAside, version));
            }

            // Most packages found to be malicious are deleted from the registry outright, so how the id is
            // spelled is judged even when there is nothing else left to judge
            var verdict = ReleaseVerdict.Unknown;
            if (IdRules.Evaluate(id) is { } spelling)
            {
                findings.Insert(0, spelling);
                verdict = ReleaseVerdict.Block;
            }

            return new(
                name,
                version,
                new(verdict, null, findings),
                integrity,
                new(StewardshipState.Unknown, notOnFeed),
                new(ExposureLevel.Unknown, notOnFeed))
            {
                Ecosystem = ecosystem,
                Facts = currentFacts
            };
        }

        var current = versions.FirstOrDefault(_ => NuGetVersion.Parse(_.Version) == NuGetVersion.Parse(version));
        // A version on the malware list is never read, so it cannot be what a release is compared with.
        // The comparison is with the last release that is not listed, which is also the one worth making.
        var comparable = reports.Count == 0
            ? versions
            : versions
                .Where(_ => !reports.Any(report => report.Covers(_.Version)))
                .ToList();
        var previous = ReleaseRules.FindPrevious(comparable, version);
        var previousFacts = previous == null ? null : await GetFacts(id, previous.Version, cancel);
        var previousIntegrity = previousFacts == null
            ? IntegrityLevel.Unknown
            : IntegrityRules.Evaluate(previousFacts, await CheckSource(previousFacts, cancel)).Level;
        var release = ReleaseRules.Evaluate(
            new(version)
            {
                Ecosystem = ecosystem,
                Id = id,
                Current = current,
                Previous = previous,
                Facts = currentFacts,
                PreviousFacts = previousFacts,
                Integrity = integrity.Level,
                PreviousIntegrity = previousIntegrity,
                NewDependencies = await NewDependencies(currentFacts, previousFacts, current?.Published, cancel),
                MaliciousVersions = reports,
                SetAside = setAside,
                MaliciousDependencies = await MaliciousDependencies(currentFacts, cancel),
                SharedOwners = await SharedOwners(currentFacts, cancel),
                Outsider = await FindOutsider(currentFacts, cancel),
                AddedOwners = await AddedOwners(currentFacts, previousFacts, cancel)
            });

        var (repository, state) = await LatestRepository(id, comparable, currentFacts, cancel);
        return new(
            name,
            version,
            release,
            integrity,
            StewardshipRules.Evaluate(versions, time.GetUtcNow(), repository, state),
            ExposureRules.Evaluate(current, versions, ecosystem))
        {
            Ecosystem = ecosystem,
            Facts = currentFacts,
            Published = current?.Published
        };
    }

    // Nothing of the package is fetched or opened. The report has settled what it is, and reading it would
    // only bring a copy of it onto this machine.
    PackageMeasure Malicious(string version, IReadOnlyList<VersionInfo> versions, IReadOnlyList<MalwareReport> reports, bool namesVersion)
    {
        var name = reports[0].Package;
        var exposure = MalwareRules.Exposure(reports);
        if (versions.Count == 0)
        {
            var notOnFeed = NotOnFeed();
            List<Finding> findings = [MalwareRules.Release(reports, namesVersion), .. notOnFeed];
            if (IdRules.Evaluate(name) is { } spelling)
            {
                findings.Insert(0, spelling);
            }

            return new(
                name,
                version,
                new(ReleaseVerdict.Block, null, findings),
                MalwareRules.Integrity(),
                new(StewardshipState.Unknown, notOnFeed),
                exposure)
            {
                Ecosystem = ecosystem
            };
        }

        var current = versions.FirstOrDefault(_ => NuGetVersion.Parse(_.Version) == NuGetVersion.Parse(version));
        var release = ReleaseRules.Evaluate(
            new(version)
            {
                Ecosystem = ecosystem,
                Id = name,
                Current = current,
                Malicious = reports
            });
        return new(
            name,
            version,
            release,
            MalwareRules.Integrity(),
            StewardshipRules.Evaluate(versions, time.GetUtcNow()),
            exposure)
        {
            Ecosystem = ecosystem,
            Published = current?.Published
        };
    }

    // The list is held in memory, so looking a dependency up costs nothing. The feed is asked only about
    // one that is on it.
    async Task<IReadOnlyList<MaliciousDependency>> MaliciousDependencies(PackageFacts? packageFacts, Cancel cancel)
    {
        if (malware == null || packageFacts == null)
        {
            return [];
        }

        var result = new List<MaliciousDependency>();
        foreach (var dependency in packageFacts.Dependencies)
        {
            var listed = await malware.GetReports(dependency, cancel);
            if (listed.Count == 0)
            {
                continue;
            }

            var reports = listed
                .Where(_ => !_.SetAside)
                .ToList();
            var every = false;
            if (reports.Count > 0)
            {
                var versions = await feed.GetVersions(dependency, cancel);
                if (packageFacts.Npm is { } npm)
                {
                    (reports, every) = Within(NpmRange.Parse(npm.Ranges.GetValueOrDefault(dependency)), versions, reports);
                }
                else
                {
                    every = versions.All(_ => reports.Any(report => report.Covers(_.Version)));
                }
            }

            result.Add(
                new(dependency, reports, every)
                {
                    SetAside = listed
                        .Where(_ => _.SetAside)
                        .ToList()
                });
        }

        return result;
    }

    // A package that half of everything on npm depends on can have been taken over for a day, years ago. npm
    // takes the versions made that day down and leaves the package. So what counts is only what installing
    // the dependency could still give: a version that is there, and that the package asking for it accepts.
    static (List<MalwareReport> Reports, bool Every) Within(NpmRange range, IReadOnlyList<VersionInfo> versions, List<MalwareReport> reports)
    {
        var accepted = versions
            .Where(_ => range.Covers(NuGetVersion.Parse(_.Version)))
            .ToList();
        if (accepted.Count > 0)
        {
            var naming = reports
                .Where(report => accepted.Any(_ => report.Covers(_.Version)))
                .ToList();
            return (naming, naming.Count > 0 && accepted.All(_ => naming.Any(report => report.Covers(_.Version))));
        }

        // Nothing it accepts is left. When a report says what became of that, it was asking for malware.
        var gone = reports
            .Where(_ => _.CoversEveryVersion() ||
                        _.Versions.Any(version => NuGetVersion.TryParse(version, out var parsed) && range.Covers(parsed)))
            .ToList();
        return (gone, gone.Count > 0);
    }

    // The owners are the ones the registry wrote down when the package was published. The package's own
    // reports are left out: those are said by the findings about the package itself.
    async Task<IReadOnlyList<SharedOwner>> SharedOwners(PackageFacts? packageFacts, Cancel cancel)
    {
        if (malwareOwners == null || packageFacts == null)
        {
            return [];
        }

        var result = new List<SharedOwner>();
        foreach (var owner in packageFacts.Owners)
        {
            var listed = (await malwareOwners.GetListed(owner, cancel))
                .Where(_ => !ids.Equals(_.Id, packageFacts.Id))
                .ToList();
            if (listed.Count > 0)
            {
                result.Add(new(owner, listed));
            }
        }

        return result;
    }

    // Acme.Widget.Extras says by its name that it belongs with Acme.Widget. Whether a name is anyone's to
    // belong with is nuget.org's call: it has to have reserved the start of the id for the owners of the
    // package named. The nearest such package is the one the name claims.
    async Task<Outsider?> FindOutsider(PackageFacts? packageFacts, Cancel cancel)
    {
        // On npm a package that belongs with others is in their scope, and nobody else can publish there
        if (ecosystem == Ecosystem.Npm ||
            ownerSearch == null ||
            packageFacts == null ||
            packageFacts.Owners.Count == 0)
        {
            return null;
        }

        var id = packageFacts.Id;
        for (var end = id.LastIndexOf('.'); end > 0; end = id.LastIndexOf('.', end - 1))
        {
            var root = await ownerSearch.FindListing(id[..end], cancel);
            if (root is not { PrefixReserved: true, Owners.Count: > 0 })
            {
                continue;
            }

            if (Shares(root.Owners, packageFacts.Owners))
            {
                return null;
            }

            // The owners in the package are those of the day it was published. One of the root's owners
            // may have been added since. And nuget.org may have reserved this id for its own owners,
            // which settles whose it is.
            var listing = await ownerSearch.FindListing(id, cancel);
            if (listing == null ||
                listing.PrefixReserved ||
                listing.Owners.Count == 0 ||
                Shares(root.Owners, listing.Owners))
            {
                return null;
            }

            return new(root.Id, listing.Owners.Order(StringComparer.OrdinalIgnoreCase).ToList());
        }

        return null;
    }

    static bool Shares(IReadOnlyList<string> left, IReadOnlyList<string> right) =>
        left.Intersect(right, StringComparer.OrdinalIgnoreCase).Any();

    // Asked only when some owners stayed: when every owner was replaced there is nobody for a new one to
    // have been publishing with
    async Task<IReadOnlyDictionary<string, bool>> AddedOwners(PackageFacts? current, PackageFacts? previous, Cancel cancel)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (ownerSearch == null ||
            current == null ||
            previous == null ||
            !Shares(current.Owners, previous.Owners))
        {
            return result;
        }

        foreach (var owner in current.Owners.Except(previous.Owners, StringComparer.OrdinalIgnoreCase))
        {
            if (await ownerSearch.OwnsWith(owner, previous.Owners, current.Id, cancel) is { } shares)
            {
                result[owner] = shares;
            }
        }

        return result;
    }

    // Asked only when the package names both a repository and a commit: there is otherwise no claim to check
    async Task<SourceCheck?> CheckSource(PackageFacts? packageFacts, Cancel cancel)
    {
        if (host == null ||
            packageFacts?.Repository is not { } repository ||
            packageFacts.Commit is not { } commit ||
            await host.GetRepository(repository, cancel) is not { } state)
        {
            return null;
        }

        // A repository that cannot be seen cannot be asked for a commit
        var found = state.Public && await host.HasCommit(repository, commit, cancel) == true;
        return new(state, found);
    }

    // Stewardship is about the package as it is now, so it is the latest version's repository that counts,
    // not the one named by an old version still in use
    async Task<(string? Repository, RepositoryState? State)> LatestRepository(
        string id,
        IReadOnlyList<VersionInfo> versions,
        PackageFacts? currentFacts,
        Cancel cancel)
    {
        if (host == null || StewardshipRules.Latest(versions) is not { } latest)
        {
            return (null, null);
        }

        var repository = currentFacts != null && NuGetVersion.Parse(latest.Version) == NuGetVersion.Parse(currentFacts.Version)
            ? currentFacts.Repository
            : await feed.GetRepository(id, latest.Version, cancel);
        if (repository == null)
        {
            return (null, null);
        }

        return (repository, await host.GetRepository(repository, cancel));
    }

    async Task<IReadOnlyList<NewDependency>> NewDependencies(PackageFacts? current, PackageFacts? previous, DateTimeOffset? published, Cancel cancel)
    {
        if (current == null || previous == null)
        {
            return [];
        }

        var result = new List<NewDependency>();
        foreach (var dependency in current.Dependencies.Except(previous.Dependencies, ids))
        {
            var versions = await feed.GetVersions(dependency, cancel);
            var (installed, unread) = await ReadInstalled(current, dependency, published, cancel);
            var code = DependencyRules.Running(current, installed);
            // Looked for only when it matters, since it can mean reading many packages
            if (code.Hooks.Count > 0 && await CameAlong(previous, dependency, published, cancel))
            {
                code = RunningCode.None;
            }

            result.Add(
                new(dependency, versions.Count > 0, versions.Min(_ => _.Published))
                {
                    Code = code,
                    Unread = unread,
                    FromOwner = !unread && installed.Count > 0 && installed.All(_ => PublishedByOwner(_, previous))
                });
        }

        return result;
    }

    // Goes by who published it and not by who owns it: a list of owners says nothing of who put the code there.
    // nuget.org does not say who published a version.
    static bool PublishedByOwner(PackageFacts dependency, PackageFacts previous) =>
        dependency.Npm?.Publisher is { } publisher &&
        previous.Owners.Contains(publisher, StringComparer.OrdinalIgnoreCase);

    // What installing the first gives of the second. One that is listed as malicious is not fetched: that it is
    // listed is a finding already.
    async Task<(IReadOnlyList<PackageFacts> Facts, bool Unread)> ReadInstalled(PackageFacts dependent, string dependency, DateTimeOffset? published, Cancel cancel)
    {
        var versions = await feed.GetVersions(dependency, cancel);
        var reports = malware == null ? [] : await malware.GetReports(dependency, cancel);
        var result = new List<PackageFacts>();
        var unread = false;
        foreach (var version in DependencyRules.Installed(dependent, dependency, versions, published))
        {
            if (reports.Any(_ => !_.SetAside && _.Covers(version)))
            {
                continue;
            }

            if (await GetFacts(dependency, version, cancel) is { } read)
            {
                result.Add(read);
            }
            else
            {
                unread = true;
            }
        }

        return (result, unread);
    }

    // Past this many packages the answer is taken to be no, which is the one that gets the release looked at
    const int searchLimit = 200;

    // A package often starts to name what it had all along through something else it depends on. Nothing new
    // then runs for anyone who installs it.
    async Task<bool> CameAlong(PackageFacts previous, string dependency, DateTimeOffset? published, Cancel cancel)
    {
        var seen = new HashSet<string>(ids)
        {
            previous.Id
        };
        IReadOnlyList<PackageFacts> level = [previous];
        while (level.Count > 0)
        {
            var next = new List<(PackageFacts Dependent, string Id)>();
            foreach (var dependent in level)
            {
                if (dependent.Dependencies.Contains(dependency, ids))
                {
                    return true;
                }

                next.AddRange(
                    dependent
                        .Dependencies
                        .Where(seen.Add)
                        .Select(_ => (dependent, _)));
            }

            if (seen.Count > searchLimit)
            {
                return false;
            }

            var read = await Task.WhenAll(next.Select(_ => ReadInstalled(_.Dependent, _.Id, published, cancel)));
            level = read
                .SelectMany(_ => _.Facts)
                .ToList();
        }

        return false;
    }

    Task<PackageFacts?> GetFacts(string id, string version, Cancel cancel) =>
        facts.GetOrAdd($"{id}/{version}", _ => new(() => ReadFacts(id, version, cancel))).Value;

    async Task<PackageFacts?> ReadFacts(string id, string version, Cancel cancel)
    {
        if (cache != null && await cache.Read(ecosystem, id, version, cancel) is { } cached)
        {
            return cached;
        }

        var read = await feed.ReadFacts(id, version, cancel);
        // What npm could not find may only have been slow to get there, and what is kept is kept for good
        if (cache != null && read is {Npm: not {ProvenanceMissing: true}})
        {
            await cache.Write(read, cancel);
        }

        return read;
    }
}
