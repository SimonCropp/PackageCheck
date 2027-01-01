namespace PackageCheck;

enum NpmSpecKind
{
    /// <summary>
    /// One version, given exactly.
    /// </summary>
    Exact,

    /// <summary>
    /// A range or a tag. Which version that is depends on the day it is asked.
    /// </summary>
    Range,

    /// <summary>
    /// Somewhere else in the same repository.
    /// </summary>
    Local,

    /// <summary>
    /// A git repository or an address that npm does not serve.
    /// </summary>
    Outside
}
