namespace PackageCheck;

/// <summary>
/// Writes measures as markdown. Version numbers and anything else that moves with an ordinary release are
/// left out on purpose, so the text changes only when a measure does.
/// </summary>
public static class SnapshotRenderer
{
    /// <param name="measures">One per package version in use.</param>
    /// <param name="usedBy">
    /// For a snapshot that spans repositories: which of them use each package. The keys are ids, and for a
    /// package from npm the id with "npm: " ahead of it, as in the headings.
    /// </param>
    public static string Render(IEnumerable<PackageMeasure> measures, IReadOnlyDictionary<string, IReadOnlyList<string>>? usedBy = null)
    {
        var sections = new List<(string Heading, PackageMeasure Measure, string Body)>();
        var groups = measures
            .GroupBy(_ => _.Title(), EcosystemText.TitleComparer)
            .OrderBy(_ => _.First().Ecosystem)
            .ThenBy(_ => _.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(_ => _.Key, StringComparer.Ordinal);
        foreach (var group in groups)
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
                var heading = distinct.Count == 1 ? measure.Title() : $"{measure.Title()} ({measure.Version})";
                sections.Add((heading, measure, body));
            }
        }

        var builder = new StringBuilder();
        builder.Append("# Package measures\n\n");
        builder.Append($"What [PackageCheck](https://github.com/SimonCropp/PackageCheck) found for each {Kinds(sections.Select(_ => _.Measure))} package in use.\n");
        builder.Append("Versions are left out, so this file changes only when the measure of a package does.\n\n");
        builder.Append("| Package | Release | Integrity | Stewardship | Exposure |\n");
        builder.Append("| --- | --- | --- | --- | --- |\n");
        var anchors = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (heading, measure, _) in sections)
        {
            builder.Append($"| [{heading}](#{UniqueAnchor(heading, anchors)}) | {measure.Release.Verdict} | {MeasureText.Describe(measure.Integrity.Level)} | {MeasureText.Describe(measure.Stewardship.State)} | {measure.Exposure.Level} |\n");
        }

        foreach (var (heading, _, body) in sections)
        {
            builder.Append($"\n## {heading}\n\n");
            builder.Append(body);
        }

        foreach (var ecosystem in Enum.GetValues<Ecosystem>())
        {
            var publishers = sections
                .Where(_ => _.Measure.Ecosystem == ecosystem)
                .SelectMany(_ => _.Measure.Facts?.Owners ?? [])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (publishers.Count == 0)
            {
                continue;
            }

            builder.Append($"\n## {PublishersHeading(ecosystem)}\n\n");
            builder.Append($"Every {ecosystem.Registry()} account that can publish a package listed above.\n\n");
            foreach (var publisher in publishers)
            {
                builder.Append($"- {publisher}\n");
            }
        }

        return builder.ToString();
    }

    internal static string PublishersHeading(Ecosystem ecosystem)
    {
        if (ecosystem == Ecosystem.Npm)
        {
            return "npm publishers trusted";
        }

        return "Publishers trusted";
    }

    static string Kinds(IEnumerable<PackageMeasure> measures)
    {
        var ecosystems = measures
            .Select(_ => _.Ecosystem)
            .ToHashSet();
        if (!ecosystems.Contains(Ecosystem.Npm))
        {
            return "NuGet";
        }

        if (ecosystems.Count == 1)
        {
            return "npm";
        }

        return "NuGet and npm";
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
            if (facts.Npm is { } npm)
            {
                Fact("Trusted publisher", npm.TrustedPublisher ?? "none");
            }
            else
            {
                Fact("Author signature", facts.AuthorSigner ?? "none");
            }

            Fact("License", facts.License ?? "none stated");
            Fact("Source", facts.Repository ?? "none stated");
            Fact(Capitalize(CapabilityRules.BuildTime(measure.Ecosystem)), BuildTime(facts, measure.Ecosystem));
            Fact("Run-time code can", ListOr(facts.RuntimeCapabilities.Select(_ => CapabilityRules.Describe(_, measure.Ecosystem)), "nothing notable"));
            if (facts.ToolCapabilities.Count > 0)
            {
                Fact($"{Capitalize(CapabilityRules.Tools(measure.Ecosystem))} can", string.Join(", ", facts.ToolCapabilities.Select(_ => CapabilityRules.Describe(_, measure.Ecosystem))));
            }

            if (facts.Npm is {UnreadCode: true})
            {
                Fact("Code that could not be read", "yes");
            }

            if (facts.NativeBinaries)
            {
                Fact("Native binaries", "yes");
            }

            if (facts.Obfuscated)
            {
                Fact("Obfuscated", "yes");
            }

            Fact("Depends on", ListOr(facts.Dependencies.Concat(facts.Npm?.OutsideDependencies ?? []), "nothing"));
        }

        if (usedBy is { Count: > 0 })
        {
            Fact("Used by", usedBy.Count > 5 ? $"{usedBy.Count} repositories" : string.Join(", ", usedBy));
        }

        return builder.ToString();
    }

    static string Capitalize(string text) =>
        $"{char.ToUpperInvariant(text[0])}{text[1..]}";

    static string BuildTime(PackageFacts facts, Ecosystem ecosystem)
    {
        if (facts.BuildHooks.Count == 0)
        {
            return "none";
        }

        var hooks = string.Join(", ", facts.BuildHooks);
        if (facts.BuildActions.Count == 0)
        {
            return hooks;
        }

        return $"{hooks}; {CapabilityRules.BuildFiles(ecosystem)} can {string.Join(", ", facts.BuildActions)}";
    }

    static string ListOr(IEnumerable<string> values, string none)
    {
        var joined = string.Join(", ", values);
        return joined.Length == 0 ? none : joined;
    }

    // The headings of npm packages can differ by case alone, which their anchors do not. GitHub numbers the
    // ones after the first.
    static string UniqueAnchor(string heading, Dictionary<string, int> taken)
    {
        var anchor = Anchor(heading);
        var count = taken.GetValueOrDefault(anchor);
        taken[anchor] = count + 1;
        if (count == 0)
        {
            return anchor;
        }

        return $"{anchor}-{count}";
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
