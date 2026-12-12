namespace Sy11a.Gate.Tests;

/// <summary>
/// The full-path rule of the sandboxed runner (#972), as the reason alone (#1369): the lint's graph read answers a refusal as the
/// sandbox's failure (SY-SANDBOX) instead of reading the could-not-start exit as a failed graph read. Null when both programs may
/// start; the reason names which program was refused.
/// </summary>
public sealed class BuildProcessProgramRefusalTests
{
    private static readonly BuildSandbox _sandbox = new([], [], "/usr/bin/bwrap");

    [Fact]
    public void TwoFullPaths_AreNoRefusal() =>
        Assert.Null(BuildProcess.UnqualifiedProgramRefusal("/usr/share/dotnet/dotnet", _sandbox));

    [Theory]
    [InlineData("bwrap")]
    [InlineData("bin/bwrap")]
    [InlineData("./bwrap")]
    public void ARelativeSandboxProgram_IsRefusedByName(string bubblewrap)
    {
        string refusal = Assert.IsType<string>(BuildProcess.UnqualifiedProgramRefusal("/usr/share/dotnet/dotnet", _sandbox with { BubblewrapPath = bubblewrap }));

        Assert.Contains("sandbox program", refusal, StringComparison.Ordinal);
        Assert.Contains(bubblewrap, refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("dotnet")]
    [InlineData("tools/dotnet")]
    public void ARelativeDotnet_IsRefusedByName(string dotnet)
    {
        string refusal = Assert.IsType<string>(BuildProcess.UnqualifiedProgramRefusal(dotnet, _sandbox));

        Assert.Contains("sandboxed dotnet program", refusal, StringComparison.Ordinal);
        Assert.Contains(dotnet, refusal, StringComparison.Ordinal);
    }

    // The sandbox program is judged first: with both relative, the refusal names bwrap.
    [Fact]
    public void BothRelative_NamesTheSandboxProgram()
    {
        string refusal = Assert.IsType<string>(BuildProcess.UnqualifiedProgramRefusal("dotnet", _sandbox with { BubblewrapPath = "bwrap" }));

        Assert.Contains("sandbox program", refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("sandboxed dotnet program", refusal, StringComparison.Ordinal);
    }

    // #1438 part b: a restore with a network of its own starts setpriv, which execs the unshare anchor and pasta; each runs by
    // its full path too, judged in the chain's order after bwrap and before dotnet. The network names its programs and a
    // resolv.conf path the rule never opens.
    [Theory]
    [InlineData("/usr/bin/setpriv", "/usr/bin/unshare", "/usr/bin/pasta", null, null)]
    [InlineData("setpriv", "/usr/bin/unshare", "/usr/bin/pasta", "sandbox network program (setpriv)", "setpriv")]
    [InlineData("/usr/bin/setpriv", "unshare", "/usr/bin/pasta", "sandbox network program (unshare)", "unshare")]
    [InlineData("/usr/bin/setpriv", "bin/unshare", "pasta", "sandbox network program (unshare)", "bin/unshare")]
    [InlineData("/usr/bin/setpriv", "/usr/bin/unshare", "pasta", "sandbox network program (pasta)", "pasta")]
    [InlineData("setpriv", "unshare", "pasta", "sandbox network program (setpriv)", "setpriv")]
    public void ARelativeNetworkProgram_IsRefusedByNameInTheChainsOrder(string setpriv, string unshare, string pasta, string? subject, string? path)
    {
        BuildSandbox sandbox = _sandbox with { OwnNetwork = new RestoreNetwork(setpriv, unshare, pasta, "/nonexistent/resolv.conf") };

        string? refusal = BuildProcess.UnqualifiedProgramRefusal("dotnet", sandbox);

        if (subject is null)
        {
            Assert.Contains("sandboxed dotnet program", refusal, StringComparison.Ordinal);
            return;
        }

        Assert.Equal($"the {subject} is not a fully qualified path, never a bare name the PATH would search (#972): {path}", refusal);
    }

    [Fact]
    public void ANullDotnetPath_Throws() =>
        _ = Assert.Throws<ArgumentNullException>(() => BuildProcess.UnqualifiedProgramRefusal(dotnetPath: null!, _sandbox));

    [Fact]
    public void ANullSandbox_Throws() =>
        _ = Assert.Throws<ArgumentNullException>(() => BuildProcess.UnqualifiedProgramRefusal("/usr/share/dotnet/dotnet", sandbox: null!));
}
