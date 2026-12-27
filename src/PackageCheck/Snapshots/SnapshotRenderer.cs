namespace PackageCheck;

/// <summary>
/// Writes measures as markdown. Version numbers and anything else that moves with an ordinary release are
/// left out on purpose, so the text changes only when a measure does.
/// </summary>
public static class SnapshotRenderer
{
    /// <param name="measures">One per package version in use.</param>
    /// <param name="usedBy">For a snapshot that spans repositories: which of them use each package id.</param>
    public static string Render(IEnumerable<PackageMeasure> measures, IReadOnlyDictionary<string, IReadOnlyList<string>>? usedBy = null)
    {
        var sections = new List<(string Heading, PackageMeasure Measure, string Body)>();
        foreach (var group in measures.GroupBy(_ => _.Id, StringComparer.OrdinalIgnoreCase).OrderBy(_ => _.Key, StringComparer.OrdinalIgnoreCase))
        {
            var users = usedBy?.GetValueOrDefault(group.Key);
            var distinct = group
                .OrderBy(_ => NuGetVersion.Parse(_.Version))
                .Select(_ => (Measure: _, Body: RenderBody(_, users)))
                .GroupBy(_ => _.Body, StringComparer.Ordinal)
                .Select(_ => _.First())
                .ToList();

            // Two versions of one package in use is rare. Only when they measure differently is the
            // version needed to tell them apart.
            foreach (var (measure, body) in distinct)
            {
                var heading = distinct.Count == 1 ? measure.Id : $"{measure.Id} ({measure.Version})";
                sections.Add((heading, measure, body));
            }
        }

        var builder = new StringBuilder();
        builder.Append("# Package measures\n\n");
        builder.Append("What [PackageCheck](https://github.com/SimonCropp/PackageCheck) found for each NuGet package in use.\n");
        builder.Append("Versions are left out, so this file changes only when the measure of a package does.\n\n");
        builder.Append("| Package | Release | Integrity | Stewardship | Exposure |\n");
        builder.Append("| --- | --- | --- | --- | --- |\n");
        foreach (var (heading, measure, _) in sections)
        {
            builder.Append($"| [{heading}](#{Anchor(heading)}) | {measure.Release.Verdict} | {MeasureText.Describe(measure.Integrity.Level)} | {MeasureText.Describe(measure.Stewardship.State)} | {measure.Exposure.Level} |\n");
        }

        foreach (var (heading, _, body) in sections)
        {
            builder.Append($"\n## {heading}\n\n");
            builder.Append(body);
        }

        var publishers = sections
            .SelectMany(_ => _.Measure.Facts?.Owners ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (publishers.Count > 0)
        {
            builder.Append("\n## Publishers trusted\n\n");
            builder.Append("Every nuget.org account that can publish a package listed above.\n\n");
            foreach (var publisher in publishers)
            {
                builder.Append($"- {publisher}\n");
            }
        }

        return builder.ToString();
    }

    static string RenderBody(PackageMeasure measure, IReadOnlyList<string>? usedBy)
    {
        var builder = new StringBuilder();

        void Answer(string label, string value, IReadOnlyList<Finding> findings)
        {
            builder.Append($"- {label}: {value}\n");
            foreach (var finding in findings.Where(_ => !_.IsNote))
            {
                builder.Append($"  - {finding.Rule}: {finding.Message}\n");
            }
        }

        void Fact(string label, string value) =>
            builder.Append($"- {label}: {value}\n");

        Answer("Release", measure.Release.Verdict.ToString(), measure.Release.Findings);
        Answer("Integrity", MeasureText.Describe(measure.Integrity.Level), measure.Integrity.Findings);
        Answer("Stewardship", MeasureText.Describe(measure.Stewardship.State), measure.Stewardship.Findings);
        Answer("Exposure", measure.Exposure.Level.ToString(), measure.Exposure.Findings);

        var facts = measure.Facts;
        if (facts != null)
        {
            Fact("Owners", ListOr(facts.Owners, "not recorded in the package"));
            Fact("Author signature", facts.AuthorSigner ?? "none");
            Fact("License", facts.License ?? "none stated");
            Fact("Source", facts.Repository ?? "none stated");
            Fact("Build-time code", BuildTime(facts));
            Fact("Run-time code can", ListOr(facts.RuntimeCapabilities.Select(CapabilityRules.Describe), "nothing notable"));
            if (facts.ToolCapabilities.Count > 0)
            {
                Fact("Tools and build code can", string.Join(", ", facts.ToolCapabilities.Select(CapabilityRules.Describe)));
            }

            if (facts.NativeBinaries)
            {
                Fact("Native binaries", "yes");
            }

            if (facts.Obfuscated)
            {
                Fact("Obfuscated", "yes");
            }

            Fact("Depends on", ListOr(facts.Dependencies, "nothing"));
        }

        if (usedBy is { Count: > 0 })
        {
            Fact("Used by", usedBy.Count > 5 ? $"{usedBy.Count} repositories" : string.Join(", ", usedBy));
        }

        return builder.ToString();
    }

    static string BuildTime(PackageFacts facts)
    {
        if (facts.BuildHooks.Count == 0)
        {
            return "none";
        }

        var hooks = string.Join(", ", facts.BuildHooks);
        return facts.BuildActions.Count == 0
            ? hooks
            : $"{hooks}; build files can {string.Join(", ", facts.BuildActions)}";
    }

    static string ListOr(IEnumerable<string> values, string none)
    {
        var joined = string.Join(", ", values);
        return joined.Length == 0 ? none : joined;
    }

    // The anchor GitHub gives a heading: lower case, spaces to hyphens, punctuation dropped
    static string Anchor(string heading)
    {
        var builder = new StringBuilder();
        foreach (var character in heading.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character) || character is '-' or '_')
            {
                builder.Append(character);
            }
            else if (character == ' ')
            {
                builder.Append('-');
            }
        }

        return builder.ToString();
    }
}
