using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1426: an outside-$HOME packages root another account could have made or seeded is a trust refusal of the run, not a
/// sandbox one: the stage's $HOME plan (BuildSandboxStage.PrepareHome) turns the TrustFailureException of RestoreHomeBinds into
/// the SY-TRUST problem with the refusal's own message, under the decision's sandbox line, and no restore runs. The $HOME plan
/// sits behind the sandbox decision, so the row needs Linux with a working bwrap and skips where the host has none. It points
/// the process HOME at a fixture home, so it runs with the other restore-home classes, alone.
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
[UnsupportedOSPlatform("windows")]
public sealed class BuildSandboxStagePackagesRootTrustTests : IDisposable
{
    private const UnixFileMode UserOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly string _root = Path.Combine("/tmp", "sy11a-pktrust-" + Guid.NewGuid().ToString("N"));

    public BuildSandboxStagePackagesRootTrustTests() => _ = Directory.CreateDirectory(_root, UserOnly);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task AnOutsidePackagesRootEveryAccountCanWrite_IsTheRunsTrustProblemAsync()
    {
        RequireLinux();
        string home = Directory.CreateDirectory(Path.Combine(_root, "home"), UserOnly).FullName;
        string repository = Directory.CreateDirectory(Path.Combine(_root, "repo"), UserOnly).FullName;
        string buildDirectory = Directory.CreateDirectory(Path.Combine(_root, "run"), UserOnly).FullName;
        string packages = Directory.CreateDirectory(Path.Combine(_root, "packages"), UserOnly).FullName;
        File.SetUnixFileMode(packages, UserOnly | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
        await RequireUsableBubblewrapAsync(repository);
        string dotnet = RealPackages.RealDotnet();
        BuildRequest request = BuildRequestBuilder.Full(
            repository,
            dotnet,
            new TrustRoots(packages, Path.GetDirectoryName(dotnet) ?? dotnet, sdkVersion: null, repository),
            tempRoot: Path.Combine(_root, "temp"));
        using EnvironmentScope scope = new(("HOME", home), ("XDG_CACHE_HOME", null), ("XDG_RUNTIME_DIR", null));

        SandboxPreparation preparation = await BuildSandboxStage.PrepareAsync(request, buildDirectory, TestContext.Current.CancellationToken);

        Assert.SkipWhen(
            string.Equals(preparation.Line, "unavailable", StringComparison.Ordinal),
            "the sandbox is unavailable on this host: " + preparation.Problem?.Message);
        ToolProblem problem = Assert.IsType<ToolProblem>(preparation.Problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.StartsWith(
            $"the packages root {packages} outside $HOME cannot be trusted: {packages} (owner {UnixIdentity.EffectiveUserId()}, mode 777) is writable by every account;",
            problem.Message,
            StringComparison.Ordinal);
        Assert.EndsWith("(#1426)", problem.Message, StringComparison.Ordinal);
        Assert.Equal("bwrap", preparation.Line);
    }

    private static async Task RequireUsableBubblewrapAsync(string repository)
    {
        SandboxProgramResolution resolution = BuildSandboxProbe.ResolveBubblewrap(repository);
        Assert.SkipUnless(resolution is { Refused: null, Path: { } }, "bwrap is not on a trusted PATH entry of this host");
        bool available = await BuildSandboxProbe.IsAvailableAsync(resolution.Path, BuildSandboxProbe.ProbeTimeout, TestContext.Current.CancellationToken);
        Assert.SkipUnless(available, "bwrap is missing or user namespaces are blocked on this host.");
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox, and with it the $HOME plan, is Linux only.");
}
