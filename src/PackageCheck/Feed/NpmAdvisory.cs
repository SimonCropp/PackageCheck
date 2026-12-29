namespace PackageCheck;

/// <summary>
/// An advisory as the endpoint behind "npm audit" gives it.
/// </summary>
/// <param name="Advisory">Where it can be read and how bad it is.</param>
/// <param name="Affected">The versions it is about.</param>
record NpmAdvisory(Advisory Advisory, NpmRange Affected)
{
    /// <summary>
    /// The advisories in the answer that are about the package.
    /// </summary>
    public static IReadOnlyList<NpmAdvisory> Read(JsonElement root, string id)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("npm answered with something that is not a list of advisories.");
        }

        var advisories = new List<NpmAdvisory>();
        if (!root.TryGetProperty(id, out var listed) || listed.ValueKind != JsonValueKind.Array)
        {
            return advisories;
        }

        foreach (var item in listed.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var url = PlainText.OneLine(Json.Text(item, "url")) ?? "an advisory with no address";
            advisories.Add(new(new(url, Severity(Json.Text(item, "severity"))), NpmRange.Parse(Json.Text(item, "vulnerable_versions"))));
        }

        return advisories;
    }

    static ExposureLevel Severity(string? severity) =>
        severity?.ToLowerInvariant() switch
        {
            "info" or "low" => ExposureLevel.Low,
            "moderate" => ExposureLevel.Moderate,
            "high" => ExposureLevel.High,
            "critical" => ExposureLevel.Critical,
            _ => ExposureLevel.Unknown
        };
}
