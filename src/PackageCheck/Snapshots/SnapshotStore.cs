namespace PackageCheck;

public enum SnapshotOutcome
{
    Matches,
    Differs,
    Accepted,

    /// <summary>
    /// The content differs from the verified file only by findings that have gone away, and answers that
    /// are better for it. There is nothing new to look at, and the verified file says more than is so.
    /// </summary>
    Eased
}

/// <param name="Path">The verified file.</param>
/// <param name="Outcome">Whether the content matched, differed, or was written as the verified file.</param>
/// <param name="ReceivedPath">Where the new text was written. Null unless the outcome is Differs or Eased.</param>
/// <param name="Changes">What differs from the verified file, package by package, ready to print.</param>
/// <param name="IsFirst">There was no verified file to compare with.</param>
public record SnapshotResult(string Path, SnapshotOutcome Outcome, string? ReceivedPath, IReadOnlyList<string> Changes, bool IsFirst = false);

/// <summary>
/// Keeps a snapshot the way Verify keeps one: the accepted text in a .verified. file that is committed,
/// and text that differs from it in a .received. file beside it that is not.
/// </summary>
public static class SnapshotStore
{
    public const string DefaultFileName = "packagecheck.verified.md";

    static readonly UTF8Encoding encoding = new(false);

    /// <param name="verifiedPath">A path whose file name contains ".verified.".</param>
    /// <param name="content">The snapshot text for the current state.</param>
    /// <param name="accept">Write the content as the verified file when it differs.</param>
    /// <param name="cancel">Stops the comparison.</param>
    public static async Task<SnapshotResult> Compare(string verifiedPath, string content, bool accept, Cancel cancel = default)
    {
        verifiedPath = Path.GetFullPath(verifiedPath);
        var receivedPath = ReceivedPathFor(verifiedPath);
        content = Normalize(content);
        var verified = File.Exists(verifiedPath) ? Normalize(await File.ReadAllTextAsync(verifiedPath, cancel)) : null;

        if (verified == content)
        {
            File.Delete(receivedPath);
            return new(verifiedPath, SnapshotOutcome.Matches, null, []);
        }

        var changes = SnapshotDiff.Describe(verified, content);
        Directory.CreateDirectory(Path.GetDirectoryName(verifiedPath)!);
        if (accept)
        {
            await File.WriteAllTextAsync(verifiedPath, content, encoding, cancel);
            File.Delete(receivedPath);
            return new(verifiedPath, SnapshotOutcome.Accepted, null, changes, verified == null);
        }

        await File.WriteAllTextAsync(receivedPath, content, encoding, cancel);
        var outcome = verified != null && SnapshotDiff.Eased(verified, content)
            ? SnapshotOutcome.Eased
            : SnapshotOutcome.Differs;
        return new(verifiedPath, outcome, receivedPath, changes, verified == null);
    }

    public static string ReceivedPathFor(string verifiedPath)
    {
        var name = Path.GetFileName(verifiedPath);
        var marker = name.LastIndexOf(".verified.", StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
        {
            throw new ArgumentException($"A snapshot file name must contain '.verified.': {name}", nameof(verifiedPath));
        }

        var received = $"{name[..marker]}.received.{name[(marker + ".verified.".Length)..]}";
        return Path.Combine(Path.GetDirectoryName(verifiedPath) ?? "", received);
    }

    // Line endings and trailing blank lines are not content
    static string Normalize(string text) =>
        $"{text.Replace("\r\n", "\n").TrimEnd()}\n";
}
