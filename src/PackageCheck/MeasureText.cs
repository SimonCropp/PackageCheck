namespace PackageCheck;

/// <summary>
/// The words used for answers wherever they are shown, so that a report and a snapshot agree.
/// </summary>
public static class MeasureText
{
    public static string Describe(this IntegrityLevel level) =>
        level switch
        {
            IntegrityLevel.None => "None",
            IntegrityLevel.Declared => "Declared",
            IntegrityLevel.SourceLinked => "Source linked",
            IntegrityLevel.Attested => "Attested",
            _ => "Unknown"
        };

    public static string Describe(this StewardshipState state) =>
        state == StewardshipState.AtRisk ? "At risk" : state.ToString();

    /// <summary>
    /// The findings that say using this version means using something on the malware list: the version
    /// itself, or a dependency of which no unlisted version is left. Unlike every other finding, these are
    /// not made acceptable by being written into a snapshot.
    /// </summary>
    public static IEnumerable<Finding> MalwareFindings(this PackageMeasure measure) =>
        measure
            .Release
            .Findings
            .Where(_ => _.Rule is "PC108" or "PC110");

    /// <summary>
    /// True when a person should look at the package. Integrity is left out: a package that names no
    /// source is common, and is not news on every run.
    /// </summary>
    public static bool NeedsAttention(this PackageMeasure measure) =>
        measure.Release.Verdict != ReleaseVerdict.Pass ||
        measure.Exposure.Level != ExposureLevel.None ||
        StewardshipRules.Rank(measure.Stewardship.State) > 0;
}
