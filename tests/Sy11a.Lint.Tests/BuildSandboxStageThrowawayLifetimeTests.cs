using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The throwaway's lifetime against the build directory (M-3, f8, #962): the throwaway that covers the run's packages root IS the
/// run's effective packages root - the restore wrote the run's packages into it and the build sandbox mounts it read-only at its
/// $HOME path - so it must hold them for the WHOLE run. The pipeline resets the per-attempt build directory between its two build
/// attempts, so a throwaway under that directory would be deleted with the run's packages before the retry's build sandbox mounts
/// it, and the run would answer SY-SANDBOX ("the read-only throwaway source does not exist") plus SY-NOTBUILT instead of the build it
/// prepared. The stage refuses that, fail closed, with both paths named (BuildSandboxStage.RequireTheThrowawayOutlivesTheBuildDirectory).
/// The guard sits behind the sandbox decision, so the rows need Linux with a working bwrap and skip where the host has none.
/// </summary>
[Collection(RestoreHomeBindsTests.SerialName)]
public sealed class BuildSandboxStageThrowawayLifetimeTests : IDisposable
{
    private readonly string _root;

    private readonly string _home;

    private readonly string _repository;

    private readonly string _packages;

    public BuildSandboxStageThrowawayLifetimeTests()
    {
        _root = Directory.CreateTempSubdirectory("sy11a-throwaway-lifetime-").FullName;
        _home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        _repository = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        _packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // The run's temp root IS the build directory: the throwaway the plan creates lives under the very directory the run
    // resets between its two build attempts, so the retry's build sandbox would find its packages gone.
    [Fact]
    public async Task ATempRootThatIsTheBuildDirectory_FailsClosedAndNamesBothPathsAsync()
    {
        string buildDirectory = Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;
        WarmTheCliPaths();

        SandboxPreparation preparation = await PrepareAsync(buildDirectory, buildDirectory);

        AssertFailsClosed(preparation, buildDirectory);
    }

    // The run's temp root UNDER the build directory: the same shape one level deeper - the throwaway is still inside the
    // directory the run resets.
    [Fact]
    public async Task ATempRootUnderTheBuildDirectory_FailsClosedAndNamesBothPathsAsync()
    {
        string buildDirectory = Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;
        WarmTheCliPaths();

        SandboxPreparation preparation = await PrepareAsync(buildDirectory, Path.Combine(buildDirectory, "temp"));

        AssertFailsClosed(preparation, buildDirectory);
    }

    // The production shape: the run's temp root is ABOVE the build directory - the build directory is
    // <tempRoot>/build - so the throwaway is a SIBLING of it and survives the reset between the two build attempts.
    // The guard must not refuse that: it would refuse every run. The restore that follows fails on the fixture's
    // empty repository; what the row pins is the guard's silence.
    [Fact]
    public async Task ATempRootAboveTheBuildDirectory_IsNotTheGuardsRefusalAsync()
    {
        string buildDirectory = Directory.CreateDirectory(Path.Combine(_root, "run")).FullName;
        WarmTheCliPaths();

        SandboxPreparation preparation = await PrepareAsync(buildDirectory, Path.Combine(_root, "temp"));

        AssertTheGuardIsSilent(preparation);
    }

    // The $HOME paths the CLI's first use warms - the first-use sentinel and the user NuGet.Config with the packages
    // folder - so the run's ONE throwaway is the HTTP cache path, and the guard names that one. The state is written
    // here, not left to the CLI the sandbox decision runs, so the row does not depend on what the host's dotnet writes
    // into the fixture home.
    private void WarmTheCliPaths()
    {
        _ = Directory.CreateDirectory(Path.Combine(_home, ".dotnet"));
        File.WriteAllText(Path.Combine(_home, ".dotnet", "10.0.113.dotnetFirstUseSentinel"), "sentinel");
        _ = Directory.CreateDirectory(Path.Combine(_home, ".nuget", "NuGet"));
        File.WriteAllText(Path.Combine(_home, ".nuget", "NuGet", "NuGet.Config"), "<configuration />");
    }

    // The stage's answer when the guard refuses: an SY-SANDBOX problem that names the throwaway, the build directory and
    // the decision.
    private void AssertFailsClosed(SandboxPreparation preparation, string buildDirectory)
    {
        ToolProblem problem = Assert.IsType<ToolProblem>(preparation.Problem);
        Assert.Equal("SY-SANDBOX", problem.Id);
        Assert.Contains(Path.Combine(_home, ".local", "share", "NuGet"), problem.Message, StringComparison.Ordinal);
        Assert.Contains(buildDirectory, problem.Message, StringComparison.Ordinal);
        Assert.Contains("decision 0009", problem.Message, StringComparison.Ordinal);
    }

    // The same run, with the guard silent: the temp root is not under the build directory, so the throwaway outlives the
    // retry and the stage does not refuse the run.
    private static void AssertTheGuardIsSilent(SandboxPreparation preparation)
        => Assert.DoesNotContain("must outlive the retry", preparation.Problem?.Message ?? string.Empty, StringComparison.Ordinal);

    // The stage's own run: the sandbox decision first (the guard sits behind it), then the $HOME plan, then the guard. A
    // host without a sandbox never reaches the guard, so the row skips with the reason named.
    private async Task<SandboxPreparation> PrepareAsync(string buildDirectory, string tempRoot)
    {
        RequireLinux();
        SandboxProgramResolution resolution = BuildSandboxProbe.ResolveBubblewrap(_repository);
        Assert.SkipUnless(resolution is { Refused: null, Path: { } }, "bwrap is not on a trusted PATH entry of this host");
        string bubblewrap = resolution.Path;
        if (!await BuildSandboxProbe.IsAvailableAsync(bubblewrap, BuildSandboxProbe.ProbeTimeout, TestContext.Current.CancellationToken))
        {
            Assert.Skip("bwrap is missing or user namespaces are blocked on this host.");
        }

        using EnvironmentScope scope = new(("HOME", _home));
        BuildRequest request = Request(tempRoot);

        SandboxPreparation preparation = await BuildSandboxStage.PrepareAsync(request, buildDirectory, TestContext.Current.CancellationToken);

        if (string.Equals(preparation.Line, "unavailable", StringComparison.Ordinal))
        {
            Assert.Skip("the sandbox is unavailable on this host: " + preparation.Problem?.Message);
        }

        return preparation;
    }

    private BuildRequest Request(string tempRoot)
    {
        string dotnet = RealPackages.RealDotnet();
        return BuildRequestBuilder.Full(
            _repository,
            dotnet,
            new TrustRoots(_packages, Path.GetDirectoryName(dotnet) ?? dotnet, sdkVersion: null, _repository),
            tempRoot: tempRoot);
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox, and with it the guard, is Linux only.");
}
