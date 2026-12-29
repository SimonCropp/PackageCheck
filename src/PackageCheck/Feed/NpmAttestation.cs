namespace PackageCheck;

/// <summary>
/// Reads the statement of what a package was built from out of what npm serves for a version. The build
/// service signs it, and npm checks the signature, the file it names and the repository before it accepts
/// the version. The signature is not checked again here.
/// </summary>
static class NpmAttestation
{
    /// <param name="root">What npm answered.</param>
    /// <param name="sha512">The hash of the package file, as lower case hexadecimal.</param>
    /// <returns>Null when the answer holds no statement about a build.</returns>
    public static NpmProvenance? Read(JsonElement root, string sha512)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("attestations", out var listed) ||
            listed.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in listed.EnumerateArray())
        {
            // The other kind of statement is npm's own, and says only that it accepted the version
            if (Json.Text(item, "predicateType")?.StartsWith("https://slsa.dev/provenance/", StringComparison.Ordinal) != true)
            {
                continue;
            }

            if (Statement(item) is { } statement)
            {
                using (statement)
                {
                    return ReadStatement(statement.RootElement, sha512);
                }
            }

            return new(null, null, false);
        }

        return null;
    }

    static JsonDocument? Statement(JsonElement item)
    {
        if (Json.Object(item, "bundle") is not { } bundle ||
            Json.Object(bundle, "dsseEnvelope") is not { } envelope ||
            Json.Text(envelope, "payload") is not { } payload)
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(Convert.FromBase64String(payload));
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    static NpmProvenance ReadStatement(JsonElement statement, string sha512)
    {
        var (repository, commit) = Json.Object(statement, "predicate") is { } predicate
            ? Source(predicate)
            : (null, null);
        return new(repository, commit, Names(statement, sha512));
    }

    static bool Names(JsonElement statement, string sha512) =>
        statement.TryGetProperty("subject", out var subjects) &&
        subjects.ValueKind == JsonValueKind.Array &&
        subjects
            .EnumerateArray()
            .Any(_ => Json.Object(_, "digest") is { } digest &&
                      string.Equals(Json.Text(digest, "sha512"), sha512, StringComparison.OrdinalIgnoreCase));

    // The first version of the format names the source under "invocation", and later ones as the first
    // thing the build resolved
    static (string? Repository, string? Commit) Source(JsonElement predicate)
    {
        if (Json.Object(predicate, "invocation") is { } invocation &&
            Json.Object(invocation, "configSource") is { } config)
        {
            return Source(config, "sha1");
        }

        if (Json.Object(predicate, "buildDefinition") is { } definition &&
            definition.TryGetProperty("resolvedDependencies", out var resolved) &&
            resolved.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in resolved.EnumerateArray())
            {
                if (Source(item, "gitCommit") is {Repository: not null} source)
                {
                    return source;
                }
            }
        }

        return (null, null);
    }

    // "git+https://github.com/acme/widget@refs/heads/main", with the commit beside it
    static (string? Repository, string? Commit) Source(JsonElement item, string hash)
    {
        var uri = Json.Text(item, "uri");
        if (uri == null)
        {
            return (null, null);
        }

        var reference = uri.IndexOf("@refs/", StringComparison.Ordinal);
        if (reference > 0)
        {
            uri = uri[..reference];
        }

        var commit = Json.Object(item, "digest") is { } digest
            ? Json.Text(digest, hash) ?? Json.Text(digest, "gitCommit") ?? Json.Text(digest, "sha1")
            : null;
        return (PlainText.OneLine(RepositoryUrl.Normalize(uri)), PlainText.OneLine(commit));
    }
}
