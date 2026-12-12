using System.Runtime.Versioning;
using Sy11a.Arch.Cli;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using static Sy11a.Arch.Tests.OfflineConsumer;

namespace Sy11a.Arch.Tests;

/// <summary>
/// E1 (#1369 S2b): when the load sandbox cannot be provided, <see cref="SolutionLoader"/> fails SY-SANDBOX and never answers
/// with a load on the host - a design-time target that would prove a load ran (it writes <c>designtime.ran</c> into its
/// project) does not run. The rows run the loader in this process, as <c>SandboxedRestoreRunnerTests</c> runs the restore:
/// <c>HOME</c>, <c>XDG_CACHE_HOME</c>, <c>TMPDIR</c> and <c>PATH</c> point at folders of the row's own (the environment is process
/// wide: the class runs in the non-parallel environment collection and puts every variable back). Linux only (decision 0009).
/// </summary>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class LoadSandboxRefusalTests : IDisposable
{
    private const string DesignTimeTarget =
        "  <Target Name=\"ProveALoad\" BeforeTargets=\"CoreCompile\" Condition=\"'$(DesignTimeBuild)' == 'true'\">\n"
        + "    <WriteLinesToFile File=\"$(MSBuildProjectDirectory)/designtime.ran\" Lines=\"ran\" Overwrite=\"true\" />\n"
        + "  </Target>\n";

    private readonly WarmHomeEnvironment _environment = new();

    private readonly TempDirectory _temp;

    private readonly string _tmp;

    public LoadSandboxRefusalTests()
    {
        _temp = _environment.Temp;
        _tmp = _environment.Tmp;
    }

    public void Dispose()
    {
        SandboxProgramTrust.OwnershipRead = null;
        _environment.Dispose();
    }

    private string Repository => _temp.Combine("repo");

    private string Ran => _temp.Combine("repo", "App", "designtime.ran");

    // `App/App.csproj` with the design-time proof target and one source file.
    private string Consumer()
    {
        _ = _temp.WriteFile("repo/App/Thing.cs", "namespace App\n{\n    public class Thing\n    {\n    }\n}\n");
        return _temp.WriteFile("repo/App/App.csproj", Project(DesignTimeTarget));
    }

    private async Task<LoadOutcome.Failed> RefusedAsync(string project)
    {
        LoadOutcome outcome = await SolutionLoader.LoadAsync(project, Path.GetDirectoryName(project)!, Repository, globalProperties: null, workspace: null, TestContext.Current.CancellationToken);
        LoadOutcome.Failed failure = Assert.IsType<LoadOutcome.Failed>(outcome);
        Assert.Equal(LoadOutcome.SandboxRuleId, failure.RuleId);
        Assert.False(File.Exists(Ran), "a load ran: the design-time target wrote " + Ran);
        Assert.Empty(Directory.EnumerateDirectories(_tmp, "sy11a-arch-load-*"));
        Assert.Empty(Directory.EnumerateDirectories(_tmp, "sy11a-arch-packages-*"));
        return failure;
    }

    // A bwrap that passes the probes and runs the restore (the real bwrap behind it, under a stand-in pasta) but fails at the
    // start of the load child with its own `bwrap: ` line: SY-SANDBOX, the child started once and never retried, and no load on the host. The stand-in
    // is trusted through the ownership seam. On the base commit the load ran in this process after the sandboxed restore: the
    // target wrote its proof.
    [Fact]
    public async Task ABwrapThatFailsForTheLoad_IsSySandboxWithNoHostLoadAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(Repository);
        string real = PathHelper.ResolveFinal("/usr/bin/bwrap") ?? string.Empty;
        Assert.SkipUnless(File.Exists(real), "no /usr/bin/bwrap behind the stand-in");
        string starts = _temp.Combine("load-starts");
        string bwrap = _temp.WriteFile(
            "bwrap-bin/bwrap",
            "#!/bin/sh\ncase \" $* \" in\n  *' __load '*) echo start >> '" + starts + "'; echo 'bwrap: Creating new namespace failed: stand-in' >&2; exit 1 ;;\nesac\nexec '" + real + "' \"$@\"\n");
        File.SetUnixFileMode(bwrap, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        // #1438 part b: the restore runs under setpriv, the unshare anchor and pasta in front of bwrap, and a confined pasta (SELinux on Fedora) may
        // not exec a stand-in bwrap in a user folder ("Permission denied"), which the decision's chain probe would refuse before
        // the load is reached. A stand-in pasta beside the stand-in bwrap runs the command after its options' `--` as it is, so
        // the restore and its probe pass through to the real bwrap; the restore's own network is not this row's subject.
        string pasta = _temp.WriteFile("bwrap-bin/pasta", "#!/bin/sh\nwhile [ \"$1\" != -- ]; do shift; done\nshift\nexec \"$@\"\n");
        File.SetUnixFileMode(pasta, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        // git's own directory after the stand-in's (the first bwrap on PATH wins): the repository pin (#1419) lists the tree
        // with git before the restore, and a PATH without git refuses the pin before the row reaches the load.
        string git = PathHelper.ResolveFinal("/usr/bin/git") ?? string.Empty;
        Assert.SkipUnless(File.Exists(git), "no /usr/bin/git for the repository pin");
        Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(bwrap) + Path.PathSeparator + Path.GetDirectoryName(git));
        SandboxProgramTrust.OwnershipRead = static _ => (Uid: 0u, Mode: 0u);

        LoadOutcome.Failed failure = await RefusedAsync(Consumer());

        Assert.Equal("the load sandbox cannot run the workspace load: the build sandbox did not start: bwrap: Creating new namespace failed: stand-in", failure.Reason);
        Assert.Equal(["start"], await File.ReadAllLinesAsync(starts, TestContext.Current.CancellationToken));
        Assert.True(Directory.Exists(_temp.Combine("repo", "App", "obj")), "the restore did not run, so the row did not reach the load");
    }

    // No bwrap on any PATH entry: SY-SANDBOX before anything runs. (The base commit refused here too, at the restore: this row
    // is the control, not a vacuity row.)
    [Fact]
    public async Task NoBwrap_IsSySandboxWithNoHostLoadAsync()
    {
        RestoreSandboxHost.SkipUnlessLinux();
        Environment.SetEnvironmentVariable("PATH", Directory.CreateDirectory(_temp.Combine("empty-bin")).FullName);

        LoadOutcome.Failed failure = await RefusedAsync(Consumer());

        Assert.Contains("bubblewrap is missing", failure.Reason, StringComparison.Ordinal);
    }
}
