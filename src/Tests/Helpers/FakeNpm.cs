using System.Formats.Tar;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Builds a package file as npm serves it: a compressed tar with everything under one folder.
/// </summary>
static class NpmFactory
{
    /// <param name="packageJson">The package.json. Null to leave it out.</param>
    /// <param name="files">Each file's path in the package and its content.</param>
    public static byte[] Create(string? packageJson, params (string Path, string Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var compressed = new GZipStream(stream, CompressionLevel.Fastest, true))
        using (var writer = new TarWriter(compressed))
        {
            if (packageJson != null)
            {
                Add(writer, "package.json", packageJson);
            }

            foreach (var (path, content) in files)
            {
                Add(writer, path, content);
            }
        }

        return stream.ToArray();
    }

    static void Add(TarWriter writer, string path, string content) =>
        writer.WriteEntry(
            new PaxTarEntry(TarEntryType.RegularFile, $"package/{path}")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content))
            });

    /// <summary>
    /// Reads a package that npm says nothing about beyond what is in it.
    /// </summary>
    public static async Task<PackageFacts> Inspect(string? packageJson, params (string Path, string Content)[] files)
    {
        using var stream = new MemoryStream(Create(packageJson, files));
        return await NpmInspector.Inspect(stream, new("acme-widget", "1.0.0"), null, default);
    }
}

/// <summary>
/// One version of a package on <see cref="FakeNpm"/>.
/// </summary>
record NpmRelease(string Version, DateTimeOffset Published)
{
    public string[] Owners { get; init; } = ["acme"];

    /// <summary>
    /// The package.json, without the name and version.
    /// </summary>
    public string PackageJson { get; init; } = """{ "license": "MIT", "repository": "github:acme/widget" }""";

    public (string Path, string Content)[] Files { get; init; } = [("index.js", "module.exports = 1;")];

    public string? Commit { get; init; } = PackageFactory.Commit;

    public string? Deprecated { get; init; }

    /// <summary>
    /// The build service npm was told to expect, by the name npm has for it.
    /// </summary>
    public string? TrustedPublisher { get; init; }

    /// <summary>
    /// The repository a build service signed for. Null for a version published without provenance.
    /// </summary>
    public string? Provenance { get; init; }

    /// <summary>
    /// The version is gone, and only the day it was published is left.
    /// </summary>
    public bool Unpublished { get; init; }
}

/// <summary>
/// The parts of registry.npmjs.org that packages are measured by, held in memory.
/// </summary>
class FakeNpm
{
    const string registry = "https://registry.npmjs.org";

    public FakeHttp Http { get; } = new();

    readonly Dictionary<string, JsonArray> advisories = new(StringComparer.Ordinal);

    public FakeNpm() =>
        Http.Add($"{registry}/-/npm/v1/security/advisories/bulk", HttpStatusCode.OK, "{}");

    static string Escape(string id) =>
        id.Replace("/", "%2f");

    /// <param name="id">The package.</param>
    /// <param name="releases">Its versions. The last one is marked as the latest.</param>
    public FakeNpm Add(string id, params NpmRelease[] releases)
    {
        var versions = new JsonObject();
        var time = new JsonObject
        {
            ["created"] = releases[0].Published.ToString("O")
        };
        foreach (var release in releases)
        {
            time[release.Version] = release.Published.ToString("O");
            if (!release.Unpublished)
            {
                versions[release.Version] = Manifest(id, release);
            }
        }

        var document = new JsonObject
        {
            ["name"] = id,
            ["dist-tags"] = new JsonObject
            {
                ["latest"] = releases.Last(_ => !_.Unpublished).Version
            },
            ["versions"] = versions,
            ["time"] = time,
            ["maintainers"] = Maintainers(releases[^1].Owners)
        };
        Http.Add($"{registry}/{Escape(id)}", HttpStatusCode.OK, document.ToJsonString());
        return this;
    }

    static JsonArray Maintainers(IEnumerable<string> names) =>
        new(names.Select(JsonNode (_) => new JsonObject
        {
            ["name"] = _,
            ["email"] = $"{_}@example.com"
        }).ToArray());

    JsonObject Manifest(string id, NpmRelease release)
    {
        var json = JsonNode.Parse(release.PackageJson)!.AsObject();
        json["name"] = id;
        json["version"] = release.Version;
        var file = NpmFactory.Create(json.ToJsonString(), release.Files);
        var address = $"{registry}/{id}/-/{id.Split('/')[^1]}-{release.Version}.tgz";
        Http.AddFile(address, file, null);

        var manifest = json.DeepClone().AsObject();
        // What npm makes of the short forms
        if (manifest["repository"] is JsonValue)
        {
            manifest["repository"] = new JsonObject
            {
                ["type"] = "git",
                ["url"] = manifest["repository"]!.GetValue<string>().Replace("github:", "git+https://github.com/") + ".git"
            };
        }

        manifest["maintainers"] = Maintainers(release.Owners);
        if (release.Commit != null)
        {
            manifest["gitHead"] = release.Commit;
        }

        if (release.Deprecated != null)
        {
            manifest["deprecated"] = release.Deprecated;
        }

        manifest["_npmUser"] = release.TrustedPublisher == null
            ? new JsonObject
            {
                ["name"] = release.Owners[0]
            }
            : new JsonObject
            {
                ["name"] = "GitHub Actions",
                ["trustedPublisher"] = new JsonObject
                {
                    ["id"] = release.TrustedPublisher
                }
            };
        var dist = new JsonObject
        {
            ["tarball"] = address,
            ["integrity"] = $"sha512-{Convert.ToBase64String(SHA512.HashData(file))}",
            ["shasum"] = Convert.ToHexStringLower(SHA1.HashData(file))
        };
        if (release.Provenance != null)
        {
            dist["attestations"] = new JsonObject
            {
                ["provenance"] = new JsonObject
                {
                    ["predicateType"] = "https://slsa.dev/provenance/v1"
                }
            };
            Attest(id, release.Version, Statement(file, release.Provenance));
        }

        manifest["dist"] = dist;
        return manifest;
    }

    static string Statement(byte[] file, string repository) =>
        $$"""
          {
            "subject": [{ "name": "pkg:npm/acme-widget", "digest": { "sha512": "{{Convert.ToHexStringLower(SHA512.HashData(file))}}" } }],
            "predicate": {
              "buildDefinition": {
                "resolvedDependencies": [
                  { "uri": "git+{{repository}}@refs/tags/v1", "digest": { "gitCommit": "{{PackageFactory.Commit}}" } }
                ]
              }
            }
          }
          """;

    /// <summary>
    /// Replaces the statement served for a version.
    /// </summary>
    public FakeNpm Attest(string id, string version, string statement, string kind = "https://slsa.dev/provenance/v1")
    {
        var answer = new JsonObject
        {
            ["attestations"] = new JsonArray(
                new JsonObject
                {
                    ["predicateType"] = "https://github.com/npm/attestation/tree/main/specs/publish/v0.1"
                },
                new JsonObject
                {
                    ["predicateType"] = kind,
                    ["bundle"] = new JsonObject
                    {
                        ["dsseEnvelope"] = new JsonObject
                        {
                            ["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(statement))
                        }
                    }
                })
        };
        Http.Add($"{registry}/-/npm/v1/attestations/{Escape(id)}@{version}", HttpStatusCode.OK, answer.ToJsonString());
        return this;
    }

    /// <summary>
    /// Makes npm list a statement for a version that it does not have when asked.
    /// </summary>
    public FakeNpm LoseAttestation(string id, string version)
    {
        Http.Add($"{registry}/-/npm/v1/attestations/{Escape(id)}@{version}", HttpStatusCode.NotFound, """{"error":"Not found"}""");
        return this;
    }

    public FakeNpm Advise(string id, string severity, string versions, string url)
    {
        if (!advisories.TryGetValue(id, out var listed))
        {
            advisories[id] = listed = [];
        }

        listed.Add(new JsonObject
        {
            ["url"] = url,
            ["severity"] = severity,
            ["vulnerable_versions"] = versions
        });
        var answer = new JsonObject();
        foreach (var (package, items) in advisories)
        {
            answer[package] = items.DeepClone();
        }

        Http.Add($"{registry}/-/npm/v1/security/advisories/bulk", HttpStatusCode.OK, answer.ToJsonString());
        return this;
    }

    /// <summary>
    /// What the search says an account maintains.
    /// </summary>
    public FakeNpm Search(string owner, params (string Id, string[] Owners)[] packages)
    {
        var answer = new JsonObject
        {
            ["total"] = packages.Length,
            ["objects"] = new JsonArray(
                packages
                    .Select(JsonNode (_) => new JsonObject
                    {
                        ["package"] = new JsonObject
                        {
                            ["name"] = _.Id,
                            ["maintainers"] = new JsonArray(_.Owners.Select(JsonNode (name) => new JsonObject
                            {
                                ["username"] = name
                            }).ToArray())
                        }
                    })
                    .ToArray())
        };
        Http.Add($"{registry}/-/v1/search?text=maintainer%3A{owner}&size=250&from=0", HttpStatusCode.OK, answer.ToJsonString());
        return this;
    }

    public NpmFeed Feed(string? cacheDirectory = null) =>
        new(Http, cacheDirectory);
}
