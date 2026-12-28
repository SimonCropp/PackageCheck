namespace PackageCheck;

record Options
{
    public const string Usage =
        """
        packagecheck [directories] [options]

        Measures the NuGet packages each repository uses and compares the result with the
        snapshot committed in that repository (packagecheck.verified.md).

        directories          Repositories, or directories that hold repositories.
                             Defaults to the current directory.

        --accept             Write the result as the verified snapshot.
        --strict             Fail on every difference from the snapshot. Without it, a run whose
                             only difference is a finding that has gone away says so and passes.
        --snapshot <file>    Keep one snapshot for all the repositories in <file>, and none
                             in the repositories themselves. The name must contain '.verified.'.
        --transitive         Include packages that restored projects pulled in as dependencies
                             (read from obj/project.assets.json).
        --cooldown <days>    Fail when a version in use was published fewer than <days> days ago.
        --history <count>    Back-test: check the last <count> releases of each package, each against
                             the release before it, and report how often each release rule fires.
                             Reads and writes no snapshot. Packages over 25 MB are skipped.
        --no-github          Do not ask GitHub about the source repositories packages name.
        --no-malware-list    Do not look packages up in the OpenSSF list of malicious packages.
                             A package on the list is then downloaded and read like any other.
        --ignore-malware-report <id>
                             Set aside one report in that list, such as MAL-2024-11505, for a package
                             that has been looked at and judged wrongly listed. The package is then
                             downloaded and read like any other, and the snapshot records that the
                             report was set aside. Can be given more than once.
        --no-malware-owners  Do not ask nuget.org who owns the packages on that list. A package that
                             shares an owner with one of them is then not held for it.
        --no-owner-search    Do not ask nuget.org's search who owns what. A package is then not held
                             for an id that starts with someone else's package, and an added owner
                             is named without saying what else that account owns.
        --no-cache           Read every package again, ignoring what was kept from earlier runs.
        --verbose            List every package, not only those that need attention.
        --help               Show this text.

        Exit code: 0 when every snapshot matches, or differs only by findings that have gone away,
        1 when one differs in any other way, a version is inside the cooldown, or a package listed
        as malicious is in use, 2 when the run could not be completed.

        GitHub is asked with the token in GITHUB_TOKEN or GH_TOKEN, or failing those the one the
        GitHub CLI is signed in with. Without a token GitHub allows 60 requests an hour.

        The list of malicious packages is downloaded whole from osv.dev and searched on this
        machine, so which packages are in use is not sent anywhere. A package on the list is
        reported without being downloaded, and fails every run while it is in use: --accept
        records it in the snapshot and does not make it pass.

        nuget.org is asked who owns the listed packages it still has, and a package in use that
        shares an owner with one of them is held. Only listed packages are asked about.

        nuget.org's search is asked about each package an id in use starts with (Acme.Widget, for
        Acme.Widget.Extras), and about each account added as an owner of a package in use. Those
        ids and account names are sent to nuget.org, which already serves the packages.
        """;

    public IReadOnlyList<string> Paths { get; init; } = [];

    public bool Accept { get; init; }

    public bool Strict { get; init; }

    public string? Snapshot { get; init; }

    public bool Transitive { get; init; }

    public int? Cooldown { get; init; }

    public int? History { get; init; }

    public bool NoGitHub { get; init; }

    public bool NoMalwareList { get; init; }

    public IReadOnlyList<string> IgnoreMalwareReports { get; init; } = [];

    public bool NoMalwareOwners { get; init; }

    public bool NoOwnerSearch { get; init; }

    public bool NoCache { get; init; }

    public bool Verbose { get; init; }

    public bool Help { get; init; }

    public static Options Parse(IReadOnlyList<string> arguments)
    {
        var options = new Options();
        var paths = new List<string>();
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];

            string Value()
            {
                if (index + 1 >= arguments.Count)
                {
                    throw new ArgumentException($"{argument} needs a value.");
                }

                return arguments[++index];
            }

            switch (argument)
            {
                case "--accept":
                    options = options with { Accept = true };
                    break;
                case "--strict":
                    options = options with { Strict = true };
                    break;
                case "--transitive":
                    options = options with { Transitive = true };
                    break;
                case "--no-cache":
                    options = options with { NoCache = true };
                    break;
                case "--no-github":
                    options = options with { NoGitHub = true };
                    break;
                case "--no-malware-list":
                    options = options with { NoMalwareList = true };
                    break;
                case "--no-malware-owners":
                    options = options with { NoMalwareOwners = true };
                    break;
                case "--no-owner-search":
                    options = options with { NoOwnerSearch = true };
                    break;
                case "--ignore-malware-report":
                    var given = Value();
                    var report = given.Trim().ToUpperInvariant();
                    // A package id here would look as if it set aside everything said about the package.
                    // Only one report is ever set aside, so that a later one is still heard.
                    if (!IsReportId(report))
                    {
                        throw new ArgumentException($"--ignore-malware-report needs the id of one report, such as MAL-2024-11505: {given}");
                    }

                    options = options with { IgnoreMalwareReports = [.. options.IgnoreMalwareReports, report] };
                    break;
                case "--verbose":
                    options = options with { Verbose = true };
                    break;
                case "--help" or "-h" or "-?":
                    options = options with { Help = true };
                    break;
                case "--snapshot":
                    var snapshot = Value();
                    if (!Path.GetFileName(snapshot).Contains(".verified.", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException($"The --snapshot file name must contain '.verified.': {snapshot}");
                    }

                    options = options with { Snapshot = snapshot };
                    break;
                case "--cooldown":
                    var days = Value();
                    if (!int.TryParse(days, out var cooldown) || cooldown < 1)
                    {
                        throw new ArgumentException($"--cooldown needs a whole number of days, 1 or more: {days}");
                    }

                    options = options with { Cooldown = cooldown };
                    break;
                case "--history":
                    var count = Value();
                    if (!int.TryParse(count, out var history) || history < 1)
                    {
                        throw new ArgumentException($"--history needs a whole number of releases, 1 or more: {count}");
                    }

                    options = options with { History = history };
                    break;
                default:
                    if (argument.StartsWith('-'))
                    {
                        throw new ArgumentException($"Unknown option: {argument}");
                    }

                    paths.Add(argument);
                    break;
            }
        }

        return options with { Paths = paths };
    }

    // MAL-, a year, and a number
    static bool IsReportId(string value)
    {
        var parts = value.Split('-');
        return parts.Length == 3 &&
               parts[0] == "MAL" &&
               parts[1].Length > 0 &&
               parts[2].Length > 0 &&
               parts[1].All(char.IsAsciiDigit) &&
               parts[2].All(char.IsAsciiDigit);
    }
}
