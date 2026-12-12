using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The sandbox decision on a platform without the build sandbox (decision 0009, #489): the gate builds unsandboxed and the
/// report says <c>sandbox: none (platform)</c>. local-ci is Linux only, so the decision is pinned through the
/// <c>supportedPlatform</c> parameter. That path starts no process and touches no file system.
/// </summary>
public sealed class BuildSandboxStagePlatformTests
{
    private const string Repo = "/work/repo";

    [Fact]
    public async Task UnsupportedPlatform_DecidesNoSandboxWithThePlatformLineAndNoProblemAsync()
    {
        (BuildSandboxStage.SandboxDecision decision, _) = await BuildSandboxStage.DecideSandboxAsync(
            Request(), "/tmp/sy11a-run", supportedPlatform: false, TestContext.Current.CancellationToken);

        Assert.Null(decision.Sandbox);
        Assert.Equal("none (platform)", decision.Line);
        Assert.Equal(BuildSandboxStage.UnsandboxedPlatformLine, decision.Line);
        Assert.Null(decision.Problem);
    }

    [Fact]
    public async Task UnsupportedPlatform_StampsOnlyTheSandboxLineOnTheRunInfoAsync()
    {
        BuildRequest request = Request();

        (_, BuildRequest stamped) = await BuildSandboxStage.DecideSandboxAsync(
            request, "/tmp/sy11a-run", supportedPlatform: false, TestContext.Current.CancellationToken);

        Assert.Equal(BuildSandboxStage.UnsandboxedPlatformLine, stamped.RunInfoTemplate.Sandbox);
        Assert.Null(stamped.SandboxReadOnlyBinds);
        Assert.Equal(request with { RunInfoTemplate = request.RunInfoTemplate with { Sandbox = BuildSandboxStage.UnsandboxedPlatformLine } }, stamped);
    }

    private static BuildRequest Request()
    {
        return BuildRequestBuilder.Full(
            Repo, "/usr/share/dotnet/dotnet", new TrustRoots("/home/u/.nuget/packages", "/usr/share/dotnet", sdkVersion: null, Repo));
    }
}
