namespace Sy11a.Gate.Tests;

/// <summary>
/// The SY-SANDBOX label of a sandboxed run (#541, #590): a nonzero exit whose first non-blank output line starts with
/// <c>bwrap: </c> is a sandbox that did not start and raises <see cref="BuildSandboxException"/>; every other
/// outcome returns normally and stays a build/restore result. The restore, the build and, since #1369, the lint's graph read share the
/// one classifier (BuildProcess.ThrowIfSandboxDidNotStart). The text-only rule has a known limit: a child that
/// prints <c>bwrap: </c> first and then fails is labelled the same way, which is still fail-closed (exit 2, no retry).
/// </summary>
public sealed class BuildProcessSandboxLabelTests
{
    private static readonly BuildSandbox _sandbox = new([], [], "/usr/bin/bwrap");

    // The classifier reads the network's paths only; the resolv.conf is never opened here.
    private static readonly BuildSandbox _ownNetworkSandbox =
        _sandbox with { OwnNetwork = new RestoreNetwork("/usr/bin/setpriv", "/usr/bin/unshare", "/usr/bin/pasta", "/nonexistent/resolv.conf") };

    [Fact]
    public void EmptyOutputWithANonzeroExit_IsNotASandboxFailure() =>
        BuildProcess.ThrowIfSandboxDidNotStart(_sandbox, new BuildProcessResult(1, string.Empty));

    [Fact]
    public void ABlankFirstLine_IsSkippedAndTheNextLineDecides()
    {
        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() =>
            BuildProcess.ThrowIfSandboxDidNotStart(_sandbox, new BuildProcessResult(1, "\r\n  \nbwrap: Can't mount proc\nmore")));

        Assert.Equal("the build sandbox did not start: bwrap: Can't mount proc", ex.Message);
    }

    [Fact]
    public void ANonzeroExitWithoutThePrefix_IsNotASandboxFailure() =>
        BuildProcess.ThrowIfSandboxDidNotStart(_sandbox, new BuildProcessResult(1, "error MSB1009: project file does not exist\nbwrap: not first"));

    [Fact]
    public void AChildThatPrintsThePrefixItself_IsLabelledASandboxFailureFailClosed()
    {
        // The known limit of #590: the text cannot tell bwrap's line from the child's. The outcome is an exception (exit 2, no retry), never a pass.
        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() =>
            BuildProcess.ThrowIfSandboxDidNotStart(_sandbox, new BuildProcessResult(1, "bwrap: printed by the repository's restore target\nBuild FAILED.")));

        Assert.Contains("bwrap: printed by the repository's restore target", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASuccessfulExit_IsNeverASandboxFailure() =>
        BuildProcess.ThrowIfSandboxDidNotStart(_sandbox, new BuildProcessResult(0, "bwrap: warning only"));

    [Fact]
    public void WithoutASandbox_ThePrefixIsIgnored() =>
        BuildProcess.ThrowIfSandboxDidNotStart(sandbox: null, result: new BuildProcessResult(1, "bwrap: whatever"));

    // #1438 part b: a restore with a network of its own starts setpriv, then the unshare anchor, then pasta, then bwrap;
    // the chain's own start failures (as measured on pasta 0^20260120 and util-linux 2.41.3) are the sandbox's too: pasta's
    // option errors (prefixed with its path), pasta's line for a command it cannot start, setpriv's own lines and
    // unshare's own lines (the anchor's namespaces refused, or the next program not executed).
    [Theory]
    [InlineData("/usr/bin/pasta: unrecognized option '--bogus'")]
    [InlineData("Failed to start command or shell: No such file or directory")]
    [InlineData("setpriv: failed to execute /usr/bin/unshare: No such file or directory")]
    [InlineData("unshare: failed to execute /usr/bin/pasta: No such file or directory")]
    [InlineData("unshare: unshare failed: Operation not permitted")]
    public void WithItsOwnNetwork_TheChainsStartFailure_IsASandboxFailure(string line)
    {
        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() =>
            BuildProcess.ThrowIfSandboxDidNotStart(_ownNetworkSandbox, new BuildProcessResult(1, line + "\nmore")));

        Assert.Equal("the build sandbox did not start: " + line, ex.Message);
    }

    // The same lines from a sandbox that starts bwrap alone (no network of its own) are the child's output, a failed
    // build or restore - and pasta's prefix is its path, so a bare `pasta: ` line is not the chain's either.
    [Theory]
    [InlineData("/usr/bin/pasta: unrecognized option '--bogus'", false)]
    [InlineData("Failed to start command or shell: No such file or directory", false)]
    [InlineData("setpriv: failed to execute /usr/bin/unshare: No such file or directory", false)]
    [InlineData("unshare: failed to execute /usr/bin/pasta: No such file or directory", false)]
    [InlineData("pasta: printed by the repository's restore target", true)]
    public void TheChainsLines_WithoutItsOwnNetworkOrWithoutPastasPath_AreNotASandboxFailure(string line, bool ownNetwork) =>
        BuildProcess.ThrowIfSandboxDidNotStart(ownNetwork ? _ownNetworkSandbox : _sandbox, new BuildProcessResult(1, line));

    [Fact]
    public void ANullResult_Throws() =>
        _ = Assert.Throws<ArgumentNullException>(() => BuildProcess.ThrowIfSandboxDidNotStart(_sandbox, result: null!));

    [Fact]
    public void ANullResultWithoutASandbox_ThrowsToo() =>
        _ = Assert.Throws<ArgumentNullException>(() => BuildProcess.ThrowIfSandboxDidNotStart(sandbox: null, result: null!));
}
