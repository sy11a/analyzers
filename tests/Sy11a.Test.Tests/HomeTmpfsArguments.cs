using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// #1485: the home part of the small tier's bwrap list on the host the test runs on (BubblewrapArguments.ClosedHomeMounts:
// the real ~/.cache, ~/.ssh and ~/.gnupg that exist, then a TMPDIR under $HOME outside them), and the refusals the sandbox
// guards answer with, spelled as the gate's guards spell them. Shared with Sy11a.Test.ProcessTests: linked, not copied.
internal static class HomeTmpfsArguments
{
    // `mountSwitch` and the folder, for each closed home folder in mount order (`--tmpfs` after the seed, `--remount-ro`
    // after the last bind).
    public static string[] Each(string mountSwitch)
    {
        List<string> arguments = [];
        foreach (string path in BubblewrapArguments.ClosedHomeMounts())
        {
            arguments.Add(mountSwitch);
            arguments.Add(path);
        }

        return [.. arguments];
    }

    // Sy11a.Gate.BuildSandboxArguments.RequireNoBindOverClosedHomeMounts.
    public static string BindRefusal(string bind, string mount) =>
        $"sandbox bind {bind} is or contains {mount}, which the sandbox closes with a tmpfs under $HOME; the bind would mount the host's folder back over it and reopen the sockets and FIFOs the tmpfs closes; bind a folder under it instead (decision 0009, #1473)";

    // Sy11a.Gate.BuildSandboxArguments.RequireWorkingDirectoryBound.
    public static string WorkingDirectoryRefusal(string workingDirectory, string closed) =>
        $"sandbox working directory {workingDirectory} lies under {closed}, which the sandbox closes with a tmpfs, and no bind of the plan mounts it back; bwrap could not chdir into it; start the step in a folder the plan binds (decision 0009, #1473)";

    // Sy11a.Test.Cli.StrykerRunner.RequirePackagesNotHidden.
    public static string PackagesRefusal(string packages, string closed) =>
        $"the NuGet packages folder {packages} lies at or under {closed}, which the small-tier sandbox closes with a tmpfs, and cannot be bound back read-only (it is a closed folder itself, lies under ~/.ssh or ~/.gnupg, contains the repository or the run folder, or is spelled through a link outside the closed folders); Stryker's build inside the sandbox would find no packages; set NUGET_PACKAGES to a folder strictly under ~/.cache or the run's TMPDIR that holds neither the repository nor the run folder, or outside ~/.cache, ~/.ssh and ~/.gnupg (#1485)";

    // Sy11a.Test.Cli.BubblewrapArguments.RelativeHomeRefusal (#1485 review minor 3).
    public static string RelativeHomeRefusal(string home) =>
        $"$HOME ({home}) is not an absolute path; the small-tier sandbox closes ~/.cache, ~/.ssh, ~/.gnupg and a TMPDIR under $HOME with a tmpfs and cannot find them under a relative $HOME; set HOME to an absolute path (#1485)";
}
