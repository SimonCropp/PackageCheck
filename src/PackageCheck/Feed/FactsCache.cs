namespace PackageCheck;

/// <summary>
/// Keeps the facts read from each package version on disk. A published version never changes, so an
/// entry is good until the shape of <see cref="PackageFacts"/> changes, which bumps the folder name.
/// </summary>
public class FactsCache(string directory)
{
    const string shape = "facts-3";
    const string npmShape = "facts-npm-1";

    static readonly JsonSerializerOptions options = new()
    {
        WriteIndented = true,
        Converters =
        {
            new JsonStringEnumConverter()
        }
    };

    /// <summary>
    /// Where everything kept between runs for the current user goes.
    /// </summary>
    public static string DefaultDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".packagecheck");

    /// <summary>
    /// The cache shared by every run for the current user.
    /// </summary>
    public static FactsCache Default { get; } = new(DefaultDirectory);

    /// <summary>
    /// The folder this cache keeps things in, which others that keep things can share.
    /// </summary>
    public string Directory { get; } = directory;

    public Task<PackageFacts?> Read(string id, string version, Cancel cancel = default) =>
        Read(Ecosystem.NuGet, id, version, cancel);

    public async Task<PackageFacts?> Read(Ecosystem ecosystem, string id, string version, Cancel cancel = default)
    {
        var path = PathFor(ecosystem, id, version);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<PackageFacts>(stream, options, cancel);
        }
        catch (JsonException)
        {
            // A damaged entry is the same as no entry
            return null;
        }
    }

    public async Task Write(PackageFacts facts, Cancel cancel = default)
    {
        var path = PathFor(facts.Npm == null ? Ecosystem.NuGet : Ecosystem.Npm, facts.Id, facts.Version);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Written beside the target then moved, so a run that is killed never leaves half an entry
        var partial = $"{path}.{Guid.NewGuid():N}.tmp";
        await using (var stream = File.Create(partial))
        {
            await JsonSerializer.SerializeAsync(stream, facts, options, cancel);
        }

        File.Move(partial, path, true);
    }

    string PathFor(Ecosystem ecosystem, string id, string version)
    {
        if (ecosystem == Ecosystem.Npm)
        {
            return Path.Combine(Directory, npmShape, $"{NpmName.FileName(id)}@{NpmName.FileName(version)}.json");
        }

        return Path.Combine(Directory, shape, id.ToLowerInvariant(), $"{version.ToLowerInvariant()}.json");
    }
}
