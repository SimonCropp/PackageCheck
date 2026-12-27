namespace PackageCheck;

/// <summary>
/// Places a version on the ladder from "no stated source" to "every assembly traces to the stated commit".
/// nuget.org publishes no build attestations, so the ladder cannot yet go higher than that for NuGet.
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
            return claimed.Level == IntegrityLevel.SourceLinked
                ? new(IntegrityLevel.Declared, [finding])
                : new(claimed.Level, [.. claimed.Findings, finding]);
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
            var missing = facts.Repository == null
                ? "the package names no source repository"
                : "the package names a source repository but no commit";
            return new(IntegrityLevel.None, [new("PC201", missing)]);
        }

        return new(IntegrityLevel.Declared, MissingForSourceLinked(facts).ToList());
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
            _ => 0
        };
}
