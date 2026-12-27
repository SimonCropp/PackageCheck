using System.ComponentModel;
using System.Diagnostics;

namespace PackageCheck;

/// <summary>
/// Finds a GitHub token the way other tools do: the environment first, then the GitHub CLI's sign-in.
/// The token is handed to <see cref="GitHubSourceHost"/> and is never written anywhere.
/// </summary>
static class GitHubToken
{
    public static string? Find()
    {
        foreach (var name in (string[]) ["GITHUB_TOKEN", "GH_TOKEN"])
        {
            if (Environment.GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return FromCli();
    }

    static string? FromCli()
    {
        try
        {
            using var process = Process.Start(
                new ProcessStartInfo("gh", "auth token")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            if (process == null)
            {
                return null;
            }

            var reading = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
            {
                process.Kill(true);
                return null;
            }

            var token = reading.GetAwaiter().GetResult().Trim();
            return process.ExitCode == 0 && token.Length > 0 ? token : null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            // The GitHub CLI is not installed, or could not be run
            return null;
        }
    }
}
