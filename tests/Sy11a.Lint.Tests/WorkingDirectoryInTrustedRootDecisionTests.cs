using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1070's delta MAJOR through the PRODUCTION entry point: the sandbox decision (<c>BuildSandboxStage.DecideSandboxAsync</c>,
/// the first thing <c>PrepareAsync</c> runs) builds the plan through <c>BuildSandboxPlan.ForWithNuGetChainAsync</c> and
/// <c>For</c>, and translates the plan's <see cref="BuildSandboxException"/> into the fail-closed SY-SANDBOX decision (no
/// sandbox, the <c>unavailable</c> line, the exception's message) - exit 2 before any restore or build starts. So a build
/// working directory (the process cwd) at or inside a packages root or an SDK root, outside the repository, is refused
/// there, not only by a hand-built plan. The rows use the host's real bwrap (the decision resolves and probes it first) and
/// the real dotnet (the NuGet chain is resolved from the working directory) and skip when the host has no usable bwrap.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class WorkingDirectoryInTrustedRootDecisionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-cwd-trusted-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Checkout => Under("checkout");

    private string Packages => Under("packages");

    private string SdkRoot => Under("dotnet");

    private string Under(string name) => Path.Combine(_root, name);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private async Task SkipUnlessBwrapWorksAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        _ = Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        _ = Directory.CreateDirectory(Packages);
        _ = Directory.CreateDirectory(Path.Combine(SdkRoot, "sdk", "10.0.106"));
        SandboxProgramResolution resolution = BuildSandboxProbe.ResolveBubblewrap(Checkout);
        Assert.SkipUnless(resolution is { Refused: null, Path: { } }, "bwrap is not on a trusted PATH entry of this host");
        Assert.SkipUnless(await BuildSandboxProbe.IsAvailableAsync(resolution.Path, BuildSandboxProbe.ProbeTimeout, Token), "bwrap is blocked on this host");
    }

    private BuildRequest Request(string workingDirectory)
    {
        string dotnet = RealPackages.RealDotnet();
        TrustRoots trust = new(Packages, SdkRoot, sdkVersion: null, Checkout);
        return BuildRequestBuilder.Full(Checkout, dotnet, trust, workingDirectory: workingDirectory);
    }

    // The sandbox decision of the request, built at the fixture's run directory.
    private async Task<BuildSandboxStage.SandboxDecision> DecideAsync(string workingDirectory)
    {
        (BuildSandboxStage.SandboxDecision decision, _) = await BuildSandboxStage.DecideSandboxAsync(Request(workingDirectory), Under("run"), supportedPlatform: true, Token);
        return decision;
    }

    // The packages root and the SDK root, equal and strictly inside: the decision is the SY-SANDBOX fail-closed shape and
    // its message names the working directory, the read-only path and the fix.
    [Theory]
    [InlineData("packages", "")]
    [InlineData("packages", "sy11a.analyzers/1.0.0")]
    [InlineData("dotnet", "")]
    [InlineData("dotnet", "sdk/10.0.106")]
    public async Task TheSandboxDecision_WithTheWorkingDirectoryAtOrInsideATrustedRoot_IsASandboxRefusalAsync(string rootName, string tail)
    {
        await SkipUnlessBwrapWorksAsync();
        string root = Path.Combine(_root, rootName);
        string workingDirectory = tail.Length is 0 ? root : Directory.CreateDirectory(Path.Combine(root, tail)).FullName;

        BuildSandboxStage.SandboxDecision decision = await DecideAsync(workingDirectory);

        Assert.Null(decision.Sandbox);
        Assert.Equal(["unavailable", "SY-SANDBOX"], [decision.Line, decision.Problem?.Id]);
        foreach (string expected in new[] { workingDirectory, "lies at or inside " + root, "run the gate from inside the repository", "the build sandbox" })
        {
            Assert.Contains(expected, decision.Problem?.Message, StringComparison.Ordinal);
        }
    }

    // Controls through the same entry point: a working directory inside the repository and one outside every trusted root
    // are decided WITH a sandbox and no problem.
    [Theory]
    [InlineData("checkout/work")]
    [InlineData("elsewhere")]
    public async Task TheSandboxDecision_WithTheWorkingDirectoryInTheRepositoryOrOutsideEveryTrustedRoot_ProvidesTheSandboxAsync(string relative)
    {
        await SkipUnlessBwrapWorksAsync();
        string workingDirectory = Directory.CreateDirectory(Path.Combine(_root, relative)).FullName;

        BuildSandboxStage.SandboxDecision decision = await DecideAsync(workingDirectory);

        Assert.Null(decision.Problem);
        Assert.NotNull(decision.Sandbox);
        Assert.Contains(workingDirectory, decision.Sandbox.WritablePaths, StringComparer.Ordinal);
    }
}
