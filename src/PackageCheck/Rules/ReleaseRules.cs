namespace PackageCheck;

record NewDependency(string Id, bool OnFeed, DateTimeOffset? FirstPublished)
{
    /// <summary>
    /// What of it runs for anyone who installs the package, and did not with the version before.
    /// </summary>
    public RunningCode Code { get; init; } = RunningCode.None;

    /// <summary>
    /// True when it is on the feed and could not be read.
    /// </summary>
    public bool Unread { get; init; }

    /// <summary>
    /// True when what comes with the package was published by an account that owned the package at the version
    /// before.
    /// </summary>
    public bool FromOwner { get; init; }
}

/// <param name="Root">
/// A package whose id this package's id starts with, and whose prefix nuget.org has reserved for its
/// owners.
/// </param>
/// <param name="Owners">Who owns this package today. None of them owns the root.</param>
record Outsider(string Root, IReadOnlyList<string> Owners);

record ReleaseInput(string Version)
{
    public Ecosystem Ecosystem { get; init; }

    /// <summary>
    /// The id as the consuming project spells it.
    /// </summary>
    public string? Id { get; init; }

    public VersionInfo? Current { get; init; }

    public VersionInfo? Previous { get; init; }

    public PackageFacts? Facts { get; init; }

    public PackageFacts? PreviousFacts { get; init; }

    public IntegrityLevel Integrity { get; init; } = IntegrityLevel.Unknown;

    public IntegrityLevel PreviousIntegrity { get; init; } = IntegrityLevel.Unknown;

    public IReadOnlyList<NewDependency> NewDependencies { get; init; } = [];

    /// <summary>
    /// Malware reports that name this version. The package is then not read, so nothing in it is compared.
    /// </summary>
    public IReadOnlyList<MalwareReport> Malicious { get; init; } = [];

    /// <summary>
    /// Malware reports that name other versions of the package, and not this one.
    /// </summary>
    public IReadOnlyList<MalwareReport> MaliciousVersions { get; init; } = [];

    /// <summary>
    /// Malware reports that name the package and have been set aside. They decide nothing and are
    /// written down.
    /// </summary>
    public IReadOnlyList<MalwareReport> SetAside { get; init; } = [];

    public IReadOnlyList<MaliciousDependency> MaliciousDependencies { get; init; } = [];

    /// <summary>
    /// Owners of this package that also own another package reported as malicious.
    /// </summary>
    public IReadOnlyList<SharedOwner> SharedOwners { get; init; } = [];

    /// <summary>
    /// Set when the id starts with the id of a package that nobody who owns this one owns.
    /// </summary>
    public Outsider? Outsider { get; init; }

    /// <summary>
    /// For an owner added since the version before: whether that account owns another package
    /// together with someone who already owned this one. An owner there is no telling for is left out.
    /// </summary>
    public IReadOnlyDictionary<string, bool> AddedOwners { get; init; } = new Dictionary<string, bool>();
}

/// <summary>
/// Judges a version against the one before it. What a package is able to do is never held against it:
/// only a change in who publishes it, or in what its code can do, is.
/// </summary>
static class ReleaseRules
{
    // The capabilities that a hijacked release needs and an ordinary minor release rarely gains
    static readonly Capability[] gated =
    [
        Capability.Network,
        Capability.Processes,
        Capability.AssemblyLoading,
        Capability.NativeCalls
    ];

    static readonly TimeSpan youngDependency = TimeSpan.FromDays(30);
    static readonly TimeSpan dormancy = TimeSpan.FromDays(730);

    /// <summary>
    /// The listed version just below the given one that was already out when it was published. A stable
    /// version is compared with a stable one when there is one.
    /// </summary>
    public static VersionInfo? FindPrevious(IReadOnlyList<VersionInfo> versions, string version)
    {
        var current = NuGetVersion.Parse(version);
        var all = versions
            .Select(_ => (Info: _, Version: NuGetVersion.Parse(_.Version)))
            .ToList();
        // A servicing release of an older line (8.0.22) can come out after a newer line starts (9.0.0),
        // and is then not what 9.0.0 followed
        var published = all.FirstOrDefault(_ => _.Version == current).Info?.Published;
        var earlier = all
            .Where(_ => _.Info.Listed)
            .Where(_ => _.Version < current)
            .Where(_ => published == null || _.Info.Published == null || _.Info.Published <= published)
            .OrderBy(_ => _.Version)
            .ToList();
        if (earlier.Count == 0)
        {
            return null;
        }

        if (!current.IsPrerelease)
        {
            var stable = earlier.LastOrDefault(_ => !_.Version.IsPrerelease);
            if (stable.Info != null)
            {
                return stable.Info;
            }
        }

        return earlier[^1].Info;
    }

    public static ReleaseCheck Evaluate(ReleaseInput input)
    {
        var registry = input.Ecosystem.Registry();
        var findings = new List<Finding>();
        var blocked = false;
        var publisherChanged = false;
        var ownerAdded = false;
        var executionChanged = false;

        void Hold(string rule, string message) =>
            findings.Add(new(rule, message));

        string Describe(IEnumerable<Capability> capabilities) =>
            DescribeAll(capabilities, input.Ecosystem);

        void Note(string rule, string message) =>
            findings.Add(
                new(rule, message)
                {
                    IsNote = true
                });

        ReleaseCheck Result()
        {
            var verdict = ReleaseVerdict.Pass;
            if (blocked)
            {
                verdict = ReleaseVerdict.Block;
            }
            else if (findings.Any(_ => !_.IsNote))
            {
                verdict = input.Facts == null ? ReleaseVerdict.Unknown : ReleaseVerdict.Hold;
            }

            return new(verdict, input.PreviousFacts?.Version, findings);
        }

        if (input.Id != null && IdRules.Evaluate(input.Id) is { } spelling)
        {
            blocked = true;
            findings.Add(spelling);
        }

        if (input.Malicious.Count > 0)
        {
            blocked = true;
            findings.Add(MalwareRules.Release(input.Malicious, true));
        }
        else if (input.MaliciousVersions.Count > 0)
        {
            // A standing fact about the package: one of its releases was malicious, so the others are
            // worth one look. It also turns up the day a report is filed against a package in use.
            Hold("PC109", $"other versions of this package are listed as malicious ({MalwareRules.Ids(input.MaliciousVersions)})");
        }

        if (input.Malicious.Count == 0 && input.SetAside.Count > 0)
        {
            findings.Add(MalwareRules.SetAside(input.SetAside, input.Version));
        }

        var current = input.Current;
        if (current == null)
        {
            blocked = true;
            Hold("PC152", $"this version is not on {registry}, though the package is");
        }
        else
        {
            if (!current.Listed)
            {
                Hold("PC151", "this version has been unlisted on nuget.org");
            }

            if (current.Deprecation != null)
            {
                Hold("PC153", $"this version is deprecated ({current.Deprecation})");
            }
        }

        // Not read on purpose, so there is nothing in it to compare and no failure to read it to report
        if (input.Malicious.Count > 0)
        {
            return Result();
        }

        var facts = input.Facts;
        if (facts == null)
        {
            Hold("PC003", "the package could not be read, so nothing in it was compared");
            return Result();
        }

        foreach (var dependency in input.MaliciousDependencies.OrderBy(_ => _.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (dependency.SetAside.Count > 0)
            {
                findings.Add(MalwareRules.SetAside(dependency));
            }

            if (dependency.Reports.Count == 0)
            {
                continue;
            }

            var reports = MalwareRules.Ids(dependency.Reports);
            if (dependency.EveryVersion)
            {
                blocked = true;
                Hold("PC110", $"depends on {dependency.Id}, which is listed as malicious ({reports})");
            }
            else
            {
                // Which version of the dependency a build gets is not known here, so this is a different
                // finding from the one above and not a milder form of it
                Hold("PC114", $"depends on {dependency.Id}, some versions of which are listed as malicious ({reports})");
            }
        }

        // A standing fact, not a change: the name claims a publisher that the package does not come from.
        // nuget.org reserves the prefix now, but packages published before it did keep their ids.
        // npm has no names like these: what goes ahead of the slash belongs to one publisher.
        if (input.Ecosystem == Ecosystem.NuGet &&
            facts.Id.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) &&
            facts.Owners.Count > 0 &&
            !facts.Owners.Contains("Microsoft", StringComparer.OrdinalIgnoreCase) &&
            (facts.AuthorSigner == null || !facts.AuthorSigner.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)))
        {
            Hold("PC106", $"the id starts with Microsoft. but the package is neither owned nor signed by Microsoft (owners: {Join(facts.Owners)})");
        }
        else if (input.Outsider is { } outsider)
        {
            // The same claim made of any other publisher. Who that publisher is comes from nuget.org,
            // which has reserved the start of the id for the owners of the package it names.
            Hold("PC117", $"the id starts with {outsider.Root}. but the package is not owned by anyone who owns {outsider.Root} (owners: {Join(outsider.Owners)})");
        }

        // A standing fact as well, and one that says nothing about this release: it holds for every
        // version the owner has a hand in
        foreach (var shared in input.SharedOwners.OrderBy(_ => _.Owner, StringComparer.OrdinalIgnoreCase))
        {
            findings.Add(MalwareRules.SharedOwner(shared));
        }

        var previous = input.PreviousFacts;
        if (previous == null)
        {
            Note(
                "PC100",
                input.Previous == null
                    ? "no earlier version to compare with"
                    : $"version {input.Previous.Version} could not be read, so nothing was compared");
            return Result();
        }

        var since = $"since {previous.Version}";

        if (facts.Owners.Count > 0 && previous.Owners.Count > 0)
        {
            var added = facts.Owners.Except(previous.Owners, StringComparer.OrdinalIgnoreCase).ToList();
            var removed = previous.Owners.Except(facts.Owners, StringComparer.OrdinalIgnoreCase).ToList();
            if (added.Count > 0)
            {
                if (removed.Count == previous.Owners.Count)
                {
                    publisherChanged = true;
                    Hold("PC102", $"every owner replaced {since}: was {Join(previous.Owners)}, now {Join(facts.Owners)}");
                }
                else
                {
                    ownerAdded = true;
                    // An account that already publishes with these owners is the usual way a project
                    // takes on a maintainer. It is said and decides nothing: an account that was taken
                    // over can be added to everything its victim owns in one go.
                    string Annotate(string owner) =>
                        input.AddedOwners.TryGetValue(owner, out var shares)
                            ? shares
                                ? $"{owner} (also owns other packages with an existing owner)"
                                : $"{owner} (owns no other package with an existing owner)"
                            : owner;

                    Hold("PC101", $"owner added {since}: {Join(added.Select(Annotate))}");
                }
            }
            else if (removed.Count > 0)
            {
                Note("PC105", $"owner removed {since}: {Join(removed)}");
            }
        }

        if (previous.AuthorSigner != null && facts.AuthorSigner == null)
        {
            publisherChanged = true;
            Hold("PC103", $"author signature dropped {since} (was signed by {previous.AuthorSigner})");
        }
        else if (previous.AuthorSigner != null && !string.Equals(previous.AuthorSigner, facts.AuthorSigner, StringComparison.Ordinal))
        {
            publisherChanged = true;
            Hold("PC104", $"author signing certificate changed {since}: was {previous.AuthorSigner}, now {facts.AuthorSigner}");
        }

        if (previous.Repository != null &&
            facts.Repository != null &&
            !string.Equals(previous.Repository, facts.Repository, StringComparison.OrdinalIgnoreCase))
        {
            publisherChanged = true;
            Hold("PC142", $"source repository changed {since}: was {previous.Repository}, now {facts.Repository}");
        }

        // The build service that npm was told to expect, which a stolen password or token does not get
        // around. A release that comes some other way is what a takeover looks like from here.
        if (previous.Npm?.TrustedPublisher is { } trusted &&
            facts.Npm?.TrustedPublisher != trusted)
        {
            publisherChanged = true;
            Hold(
                "PC143",
                facts.Npm?.TrustedPublisher is { } other
                    ? $"trusted publisher changed {since}: was {trusted}, now {other}"
                    : $"no longer published by its trusted publisher {since}: was {trusted}, now an account");
        }

        var hooksAdded = facts.BuildHooks.Except(previous.BuildHooks).ToList();
        if (hooksAdded.Count > 0)
        {
            executionChanged = true;
            Hold("PC111", $"{CapabilityRules.BuildTime(input.Ecosystem)} added {since}: {Join(hooksAdded)}");
        }

        var actionsAdded = facts.BuildActions.Except(previous.BuildActions).ToList();
        if (actionsAdded.Count > 0)
        {
            executionChanged = true;
            Hold("PC112", $"{CapabilityRules.BuildFiles(input.Ecosystem)} can now {Join(actionsAdded)} ({since})");
        }

        var toolsAdded = facts.ToolCapabilities.Except(previous.ToolCapabilities).Where(gated.Contains).ToList();
        if (toolsAdded.Count > 0)
        {
            executionChanged = true;
            Hold("PC113", $"{CapabilityRules.Tools(input.Ecosystem)} can now {Describe(toolsAdded)} ({since})");
        }

        var breaking = IsBreakingStep(previous.Version, facts.Version);
        var capabilitiesAdded = facts.RuntimeCapabilities.Except(previous.RuntimeCapabilities).ToList();
        var gatedAdded = breaking ? [] : capabilitiesAdded.Where(gated.Contains).ToList();
        if (gatedAdded.Count > 0)
        {
            executionChanged = true;
            Hold("PC121", $"can now {Describe(gatedAdded)}, new in a minor or patch release ({since})");
        }

        var otherAdded = capabilitiesAdded.Except(gatedAdded).ToList();
        if (otherAdded.Count > 0)
        {
            Note("PC120", $"can now {Describe(otherAdded)} ({since})");
        }

        if (facts.NativeBinaries && !previous.NativeBinaries)
        {
            if (breaking)
            {
                Note("PC124", $"native binaries added {since}");
            }
            else
            {
                executionChanged = true;
                Hold("PC122", $"native binaries added in a minor or patch release ({since})");
            }
        }

        if (facts.Obfuscated && !previous.Obfuscated)
        {
            executionChanged = true;
            Hold("PC123", $"code is obfuscated, and was not in {previous.Version}");
        }

        var young = new List<NewDependency>();
        foreach (var dependency in input.NewDependencies.OrderBy(_ => _.Id, StringComparer.OrdinalIgnoreCase))
        {
            var code = dependency.Code;
            var runs = code.Hooks.Count > 0;
            if (runs)
            {
                // Judged like code of the package's own (PC111): whoever installs the one runs the other
                executionChanged = true;
                List<string> abilities =
                [
                    .. code.Actions,
                    .. code
                        .Capabilities
                        .Where(gated.Contains)
                        .Select(_ => CapabilityRules.Describe(_, input.Ecosystem))
                ];
                var able = abilities.Count == 0 ? "" : $", which can {Join(abilities)}";
                Hold("PC133", $"new dependency {since} brings {CapabilityRules.BuildTime(input.Ecosystem)}: {dependency.Id} ({Join(code.Hooks)}{able})");
            }

            if (!dependency.OnFeed)
            {
                executionChanged = true;
                Hold("PC132", $"new dependency {dependency.Id} is not on {registry}");
            }
            else if (current?.Published is { } published &&
                     dependency.FirstPublished is { } first &&
                     published - first < youngDependency)
            {
                young.Add(dependency);
            }
            else if (dependency.Unread)
            {
                Note("PC130", $"new dependency {since}: {dependency.Id}, which could not be read");
            }
            else if (!runs)
            {
                Note("PC130", $"new dependency {since}: {dependency.Id}");
            }
        }

        // An npm package with native code has a package of its own for each platform, and they arrive
        // twenty at a time. What they depend on is all named in the snapshot.
        if (input.Ecosystem == Ecosystem.Npm && young.Count > 3)
        {
            Hold("PC131", $"new dependencies first appeared less than 30 days before this release: {Join(young.Take(3).Select(_ => _.Id))} and {young.Count - 3} more");
        }
        else
        {
            foreach (var dependency in young)
            {
                Hold("PC131", $"new dependency {dependency.Id} first appeared less than 30 days before this release");
            }
        }

        // Whoever holds the other end can change what it gives at any time, and npm looks at none of it
        foreach (var outside in (facts.Npm?.OutsideDependencies ?? []).Except(previous.Npm?.OutsideDependencies ?? []))
        {
            executionChanged = true;
            Hold("PC132", $"new dependency {outside} is not fetched from {registry}");
        }

        if (IntegrityRules.Rank(input.Integrity) < IntegrityRules.Rank(input.PreviousIntegrity))
        {
            Hold(
                "PC141",
                $"traceability to source dropped {since}: was {MeasureText.Describe(input.PreviousIntegrity)}, now {MeasureText.Describe(input.Integrity)}");
        }

        if (current?.Published is { } released &&
            input.Previous?.Published is { } before &&
            released - before > dormancy)
        {
            Note("PC161", "first release in more than two years");
        }

        // An added owner had no part in a dependency that one of the earlier owners published, and that owner
        // could have put the same code in the package itself. Any other change of publisher may mean that the
        // earlier owner's account is no longer in the right hands.
        var suspect = young.Any(_ => publisherChanged || !_.FromOwner);
        if ((publisherChanged || ownerAdded) && (executionChanged || suspect))
        {
            blocked = true;
            Hold("PC190", "who publishes the package and what its code can do both changed in this one release");
        }

        return Result();
    }

    // Under semantic versioning a new major version, or a new minor version below 1.0, may change anything
    static bool IsBreakingStep(string from, string to)
    {
        var previous = NuGetVersion.Parse(from);
        var current = NuGetVersion.Parse(to);
        if (previous.Major != current.Major)
        {
            return true;
        }

        return current.Major == 0 && previous.Minor != current.Minor;
    }

    static string DescribeAll(IEnumerable<Capability> capabilities, Ecosystem ecosystem) =>
        Join(capabilities.Order().Select(_ => CapabilityRules.Describe(_, ecosystem)));

    static string Join(IEnumerable<string> values) =>
        string.Join(", ", values);
}
