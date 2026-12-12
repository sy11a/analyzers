using System.Diagnostics;

namespace Sy11a.Gate;

// The three NuGet home words: DOTNET_CLI_HOME (the dotnet CLI's home, and with
// it the home the NuGet folders hang under), NUGET_COMMON_APPLICATION_DATA
// (the machine-wide configuration folder) and XDG_DATA_HOME (the XDG data
// folder). NuGet.Common reads them before HOME and USERPROFILE, so a host that
// sets one of them resolves its global-packages root somewhere else than the
// default under the home directory.
//
// #1246 slice D review m1: the children that take the gate's environment
// allowlist would otherwise lose them - the allowlist clears the environment
// and names none of the three - so the nuget-locals probe reports a
// global-packages root the build does not use, and the stryker-install writes
// its first-run state under a home that may be read-only. Copying the words
// onto the start info after the allowlist makes the probe report the root the
// build uses; the install's own entries are set after the copy and still win.
//
// None of the three loads code: they name folders, not a program, so
// forwarding them hands the child no loader, profiler or hook (the #1042
// class) - only a path.
//
// It lives in the Gate with HostPackagesRoot (#1369 S3-0), and is public
// because the Stryker install of Sy11a.Test copies the same words and no
// InternalsVisibleTo grant of the gate reaches Sy11a.Test.
public static class NuGetHomeWords
{
    // The names as the host sets them: NuGet reads them case-insensitively on
    // Windows and under these exact names on Unix.
    private static readonly string[] _names =
    [
        "DOTNET_CLI_HOME",
        "NUGET_COMMON_APPLICATION_DATA",
        "XDG_DATA_HOME",
    ];

    // Copies the host's value of every word the host sets: a word the host
    // leaves unset (or sets empty) is not copied, so the child keeps the
    // value the allowlist gave it and resolves its own default.
    public static void CopyFromHost(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        foreach (string name in _names)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(value))
            {
                startInfo.Environment[name] = value;
            }
        }
    }
}
