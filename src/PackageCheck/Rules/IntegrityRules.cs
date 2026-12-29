namespace PackageCheck;

/// <summary>
/// Places a version on the ladder from "no stated source" to "every assembly traces to the stated commit",
/// and to "a build service signed what it was built from". nuget.org publishes no build attestations, so
/// a NuGet package cannot yet get to the last. JavaScript has nothing in it that traces it to source, so
/// for an npm package the last is the only way past what its publisher says of it.
/// </summary>
static class IntegrityRules
{
    /// <param name="facts">What was read from the package.</param>
    /// <param name="check">
    /// What the host of the repository the package names said about it. Null when it was not asked.
    /// </param>
    public static Integrity Evaluate(PackageFacts? facts, SourceCheck? check = null)
    {
        var claimed = Claimed(facts);
        if (check == null || facts?.Repository == null || facts.Commit == null)
        {
            return claimed;
        }

        // A claim that is contradicted is worth less than no claim
        if (check.Repository.Public && !check.CommitFound)
        {
            return new(IntegrityLevel.None, [new("PC208", "the commit the package names is not in the repository it names")]);
        }

        if (!check.Repository.Public)
        {
            Finding finding = new("PC207", "the source repository the package names is not public or no longer exists");
            if (claimed.Level is IntegrityLevel.SourceLinked or IntegrityLevel.Attested)
            {
                return new(IntegrityLevel.Declared, [finding]);
            }

            return new(claimed.Level, [.. claimed.Findings, finding]);
        }

        return claimed;
    }

    // What the package itself supports, before anyone outside it is asked
    static Integrity Claimed(PackageFacts? facts)
    {
        if (facts == null)
        {
            return new(IntegrityLevel.Unknown, [new("PC200", "the package could not be read")]);
        }

        if (facts.Npm != null)
        {
            return ClaimedOnNpm(facts, facts.Npm);
        }

        var source = facts.Source;
        var traced = source.Assemblies > 0 &&
                     source.WithSymbols == source.Assemblies &&
                     source.SourceLinked == source.Assemblies &&
                     source.Deterministic == source.Assemblies &&
                     (facts.Commit == null || source.MatchingCommit == source.Assemblies);
        if (traced)
        {
            return new(IntegrityLevel.SourceLinked, []);
        }

        if (facts.Repository == null || facts.Commit == null)
        {
            return Undeclared(facts);
        }

        return new(IntegrityLevel.Declared, MissingForSourceLinked(facts).ToList());
    }

    static Integrity Undeclared(PackageFacts facts)
    {
        var missing = facts.Repository == null
            ? "the package names no source repository"
            : "the package names a source repository but no commit";
        return new(IntegrityLevel.None, [new("PC201", missing)]);
    }

    static Integrity ClaimedOnNpm(PackageFacts facts, NpmFacts npm)
    {
        var provenance = npm.Provenance;
        // A statement about something else is worse than none, the same as a commit that is not there
        if (provenance is {NamesPackage: false})
        {
            return new(IntegrityLevel.None, [new("PC211", "the provenance does not name the file npm has")]);
        }

        if (provenance?.Repository is { } built &&
            facts.Repository != null &&
            !string.Equals(built, facts.Repository, StringComparison.OrdinalIgnoreCase))
        {
            return new(IntegrityLevel.None, [new("PC211", $"the provenance is for a build of {built}, which is not the repository the package names")]);
        }

        if (provenance is {Repository: not null, Commit: not null})
        {
            return new(IntegrityLevel.Attested, []);
        }

        if (facts.Repository == null || facts.Commit == null)
        {
            return Undeclared(facts);
        }

        var finding = new Finding("PC210", "published without provenance, so the commit is only what the publisher says");
        if (npm.ProvenanceMissing)
        {
            finding = new("PC212", "npm lists provenance for this version and does not have it");
        }
        else if (provenance != null)
        {
            finding = new("PC212", "the provenance does not say which repository and commit the package was built from");
        }

        return new(IntegrityLevel.Declared, [finding]);
    }

    // Worded without counts, so that adding a target framework does not reword the finding
    static IEnumerable<Finding> MissingForSourceLinked(PackageFacts facts)
    {
        var source = facts.Source;
        if (source.Assemblies == 0)
        {
            yield return new("PC202", "the package has no assemblies to trace");
            yield break;
        }

        if (source.WithSymbols < source.Assemblies)
        {
            yield return new("PC203", source.WithSymbols == 0 ? "no symbols are published" : "symbols are missing for some assemblies");
        }
        else if (source.SourceLinked < source.Assemblies)
        {
            yield return new("PC204", source.SourceLinked == 0 ? "the symbols carry no Source Link" : "Source Link is missing for some assemblies");
        }
        else if (source.MatchingCommit < source.Assemblies)
        {
            yield return new("PC205", "Source Link points at a different commit from the one the package names");
        }

        if (source.Deterministic < source.Assemblies)
        {
            yield return new("PC206", source.Deterministic == 0 ? "the build is not deterministic" : "some assemblies were not built deterministically");
        }
    }

    /// <summary>
    /// Position on the ladder. Unknown ranks lowest so that it is never taken for a drop from a known level.
    /// </summary>
    public static int Rank(IntegrityLevel level) =>
        level switch
        {
            IntegrityLevel.None => 1,
            IntegrityLevel.Declared => 2,
            IntegrityLevel.SourceLinked => 3,
            IntegrityLevel.Attested => 4,
            _ => 0
        };
}
