namespace PackageCheck;

/// <summary>
/// Whether a version looks like an ordinary release of its package, judged against the version before it.
/// </summary>
public enum ReleaseVerdict
{
    Unknown,
    Pass,
    Hold,
    Block
}

/// <summary>
/// How far a version can be traced back to source. A ladder: each level includes the ones before it.
/// </summary>
public enum IntegrityLevel
{
    Unknown,
    None,
    Declared,
    SourceLinked,
    Attested
}

/// <summary>
/// Whether anything the package needs is being left undone. Not a measure of release frequency.
/// </summary>
public enum StewardshipState
{
    Unknown,
    Active,
    Stable,
    AtRisk,
    Stalled,
    Ended
}

/// <summary>
/// The worst known advisory that affects a version.
/// </summary>
public enum ExposureLevel
{
    Unknown,
    None,
    Low,
    Moderate,
    High,
    Critical
}

/// <summary>
/// Something code in a package is able to do. Reported as a profile, never held against a package for existing.
/// </summary>
public enum Capability
{
    Network,
    Processes,
    AssemblyLoading,
    CodeGeneration,
    NativeCalls,
    FileSystem,
    EnvironmentVariables,
    Registry
}

/// <param name="Rule">Stable identifier of the rule that produced the finding.</param>
/// <param name="Message">What was found, in words that stay the same while the package stays the same.</param>
public record Finding(string Rule, string Message)
{
    /// <summary>
    /// A note informs but does not decide the answer. Notes are left out of snapshots.
    /// </summary>
    public bool IsNote { get; init; }
}

public record ReleaseCheck(ReleaseVerdict Verdict, string? ComparedWith, IReadOnlyList<Finding> Findings);

public record Integrity(IntegrityLevel Level, IReadOnlyList<Finding> Findings);

public record Stewardship(StewardshipState State, IReadOnlyList<Finding> Findings);

public record Exposure(ExposureLevel Level, IReadOnlyList<Finding> Findings);

/// <summary>
/// The four separate answers for one version of one package. They are never blended into a number.
/// </summary>
public record PackageMeasure(
    string Id,
    string Version,
    ReleaseCheck Release,
    Integrity Integrity,
    Stewardship Stewardship,
    Exposure Exposure)
{
    public Ecosystem Ecosystem { get; init; }

    public PackageFacts? Facts { get; init; }

    public DateTimeOffset? Published { get; init; }
}

public record Advisory(string Url, ExposureLevel Severity);

/// <summary>
/// What the feed says about one version. Unlike <see cref="PackageFacts"/> this changes over time.
/// </summary>
public record VersionInfo(string Version, DateTimeOffset? Published, bool Listed)
{
    public string? Deprecation { get; init; }

    /// <summary>
    /// The version the publisher says is the current one, where the feed lets them say. When no version
    /// is marked, the highest one stands in for it.
    /// </summary>
    public bool IsLatest { get; init; }

    public IReadOnlyList<Advisory> Advisories { get; init; } = [];
}
