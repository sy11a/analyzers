using System.Diagnostics;
using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// <see cref="ChildProcessStartInfo.PrependTrustedGitDirectory"/> (#1219 item 4): the directory of the git the gate resolved
/// goes in front of the child's own PATH, so a child that starts git by name finds that one first. A PATH that is empty or
/// absent becomes the directory alone; a git that does not resolve (none on the trusted PATH, or one the ownership check
/// refuses) leaves the PATH as the gate gave it. The PATH and the current directory are process wide and are put back. Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ChildProcessStartInfoTrustedGitTests : IDisposable
{
    private readonly SandboxProgramScratch _scratch = new("sy11a-trustedgit-path-");

    public void Dispose()
    {
        RootOwnedSeam.Reset();
        _scratch.Dispose();
    }

    private ProcessStartInfo StartInfo(string? path)
    {
        ProcessStartInfo startInfo = ChildProcessStartInfo.Create("/bin/sh", [], _scratch.Checkout);
        if (path is null)
        {
            _ = startInfo.Environment.Remove("PATH");
        }
        else
        {
            startInfo.Environment["PATH"] = path;
        }

        return startInfo;
    }

    // A trusted git alone on the process PATH, answered as root-owned: the resolution finds it.
    private string PlantTrustedGit()
    {
        SandboxProgramScratch.RequireLinux();
        _ = PlantedGit.Plant(_scratch.PlantBin, "#!/bin/sh\nexit 0\n");
        ProcessStateScope.SetPath(_scratch.PlantBin);
        RootOwnedSeam.Set();
        return _scratch.PlantBin;
    }

    [Fact]
    public void PrependTrustedGitDirectory_PutsTheTrustedGitDirectoryInFrontOfTheChildsPath()
    {
        string directory = PlantTrustedGit();
        ProcessStartInfo startInfo = StartInfo("/usr/bin:/bin");

        ChildProcessStartInfo.PrependTrustedGitDirectory(startInfo, _scratch.Checkout);

        Assert.Equal(directory + ":/usr/bin:/bin", startInfo.Environment["PATH"]);
    }

    [Fact]
    public void PrependTrustedGitDirectory_AnEmptyPath_BecomesTheDirectoryAlone()
    {
        string directory = PlantTrustedGit();
        ProcessStartInfo startInfo = StartInfo(string.Empty);

        ChildProcessStartInfo.PrependTrustedGitDirectory(startInfo, _scratch.Checkout);

        Assert.Equal(directory, startInfo.Environment["PATH"]);
    }

    [Fact]
    public void PrependTrustedGitDirectory_NoPathAtAll_BecomesTheDirectoryAlone()
    {
        string directory = PlantTrustedGit();
        ProcessStartInfo startInfo = StartInfo(path: null);

        ChildProcessStartInfo.PrependTrustedGitDirectory(startInfo, _scratch.Checkout);

        Assert.Equal(directory, startInfo.Environment["PATH"]);
    }

    [Fact]
    public void PrependTrustedGitDirectory_WithNoGitOnTheTrustedPath_LeavesThePathAsItIs()
    {
        SandboxProgramScratch.RequireLinux();
        ProcessStateScope.SetPath(PlantedGit.CreateEmptyBin(_scratch.Base));
        ProcessStartInfo startInfo = StartInfo("/usr/bin:/bin");

        ChildProcessStartInfo.PrependTrustedGitDirectory(startInfo, _scratch.Checkout);

        Assert.Equal("/usr/bin:/bin", startInfo.Environment["PATH"]);
    }

    [Fact]
    public void PrependTrustedGitDirectory_WithAGitTheOwnershipCheckRefuses_LeavesThePathAsItIs()
    {
        SandboxProgramScratch.RequireLinux();
        _ = PlantedGit.Plant(_scratch.PlantBin, "#!/bin/sh\nexit 0\n");
        ProcessStateScope.SetPath(_scratch.PlantBin);
        ProcessStartInfo startInfo = StartInfo("/usr/bin:/bin");

        ChildProcessStartInfo.PrependTrustedGitDirectory(startInfo, _scratch.Checkout);

        Assert.Equal("/usr/bin:/bin", startInfo.Environment["PATH"]);
    }

    [Fact]
    public void PrependTrustedGitDirectory_NullArguments_AreRefused()
    {
        _ = Assert.Throws<ArgumentNullException>(
            () => ChildProcessStartInfo.PrependTrustedGitDirectory(null!, _scratch.Checkout));
        _ = Assert.Throws<ArgumentNullException>(
            () => ChildProcessStartInfo.PrependTrustedGitDirectory(StartInfo("/bin"), null!));
    }
}
