namespace PackageCheck;

/// <summary>
/// Downloads are read once and thrown away: what is kept is the facts read from them.
/// </summary>
static class TempFile
{
    /// <summary>
    /// A file that is deleted when it is closed, and that nothing else can open.
    /// </summary>
    public static FileStream Create() =>
        new(
            Path.Combine(Path.GetTempPath(), $"packagecheck-{Guid.NewGuid():N}.tmp"),
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            81920,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous);
}
