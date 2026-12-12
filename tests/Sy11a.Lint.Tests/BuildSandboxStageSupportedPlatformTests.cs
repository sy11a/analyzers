using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The other side of the <c>supportedPlatform</c> parameter (#489): a supported platform goes the sandbox way (the bwrap probe
/// and the NuGet config chain, decision 0009), never the unsandboxed platform line. Real dotnet and a real temp repository.
/// </summary>
public sealed class BuildSandboxStageSupportedPlatformTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-sandbox-stage-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task SupportedPlatform_GoesTheSandboxWay_NotThePlatformLineAsync()
    {
        string repository = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        string runDir = Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;
        string dotnet = RealPackages.RealDotnet();
        TrustRoots trust = new(Path.Combine(repository, "packages"), Path.GetDirectoryName(dotnet)!, sdkVersion: null, repository);
        BuildRequest request = BuildRequestBuilder.Full(repository, dotnet, trust, target: Path.Combine(repository, "App.slnx"));

        (BuildSandboxStage.SandboxDecision decision, BuildRequest stamped) = await BuildSandboxStage.DecideSandboxAsync(
            request, runDir, supportedPlatform: true, TestContext.Current.CancellationToken);

        Assert.NotEqual(BuildSandboxStage.UnsandboxedPlatformLine, decision.Line, StringComparer.Ordinal);
        Assert.NotEqual(BuildSandboxStage.UnsandboxedPlatformLine, stamped.RunInfoTemplate.Sandbox, StringComparer.Ordinal);
        if (string.Equals(decision.Line, "bwrap", StringComparison.Ordinal))
        {
            Assert.NotNull(decision.Sandbox);
            Assert.Null(decision.Problem);
        }
        else
        {
            Assert.Equal("unavailable", decision.Line);
            Assert.Equal("SY-SANDBOX", decision.Problem?.Id);
        }
    }
}
