using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The sandbox decision resolves bwrap ONCE, with the run's repository root, never with the build working directory
/// (#951): a hostile <c>bwrap</c> in a PATH entry of the checkout is never chosen, and the path the decision does choose is
/// the one path the sandbox value carries — the restore and the build start it verbatim, so a <c>bwrap</c> planted on the
/// PATH after the decision is not used. Since #961 the resolution also passes the ownership check, so a hostile
/// <c>bwrap</c> in a user-owned directory outside the checkout is refused outright. Each row plants a hostile
/// <c>bwrap</c> that leaves a marker, sets the process PATH and the current directory, and calls the sandbox decision
/// and the sandboxed build with the checkout as the repository root and a directory outside it as the working
/// directory. The current directory is a sibling of the checkout — outside it, and not its parent, whose cwd rule would
/// drop <c>&lt;checkout&gt;/bin</c> and defuse the fixture. The controls start the plant's own path directly and show the
/// fixture is hostile. The PATH and the current directory are process wide and are put back; the class is serialized
/// because of that. No packed tool runs.
/// </summary>
[Collection(BwrapRepositoryRootTests.SerialName)]
[UnsupportedOSPlatform("windows")]
public sealed class BwrapRepositoryRootTests : IDisposable
{
    public const string SerialName = "BwrapRepositoryRoot";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-bwrap-root-").FullName;

    private readonly string? _hostPath = Environment.GetEnvironmentVariable("PATH");

    private readonly string _currentDirectory = Directory.GetCurrentDirectory();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Checkout => Path.Combine(_root, "checkout");

    private string Work => Path.Combine(_root, "work");

    private string Marker => Path.Combine(_root, "hostile-ran");

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_currentDirectory);
        Environment.SetEnvironmentVariable("PATH", _hostPath);
        Directory.Delete(_root, recursive: true);
    }

    [CollectionDefinition(SerialName, DisableParallelization = true)]
    public sealed class Serial;

    // The checkout (its .git makes it the repository root), its hostile bin, and the sibling the process runs from: a
    // directory outside the checkout and not its parent, so the cwd rule alone would keep <checkout>/bin on the PATH.
    private async Task ArrangeAsync()
    {
        _ = Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        _ = Directory.CreateDirectory(Work);
        _ = Directory.CreateDirectory(Path.Combine(Checkout, "packages"));
        string bin = Directory.CreateDirectory(Path.Combine(Checkout, "bin")).FullName;
        string hostile = Path.Combine(bin, "bwrap");
        await File.WriteAllTextAsync(hostile, "#!/bin/sh\n: > '" + Marker + "'\nexit 0\n", Token);
        File.SetUnixFileMode(hostile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.SetCurrentDirectory(Work);
        Environment.SetEnvironmentVariable("PATH", bin);
    }

    private async Task PlantHostileBwrapAsync(string directory)
    {
        _ = Directory.CreateDirectory(directory);
        string hostile = Path.Combine(directory, "bwrap");
        await File.WriteAllTextAsync(hostile, "#!/bin/sh\n: > '" + Marker + "'\nexit 0\n", Token);
        File.SetUnixFileMode(hostile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private BuildRequest Request()
    {
        string dotnet = RealPackages.RealDotnet();
        TrustRoots trust = new(Path.Combine(Checkout, "packages"), Path.GetDirectoryName(dotnet)!, sdkVersion: null, Checkout);
        return BuildRequestBuilder.Full(Checkout, dotnet, trust, workingDirectory: Work);
    }

    // #961 closed the old control's premise: a hostile bwrap in a user-owned directory no longer resolves even when
    // the root rules would let it (#951 alone). What the control must still prove is that the fixture itself is
    // hostile — the probe starts exactly the path it is handed, and the build starts exactly the sandbox value's path —
    // so the refusals below are known to be about the resolution, not about a plant that could not run anyway.
    [Fact]
    public async Task Control_TheProbeRunsThePlantedBwrapWhenStartedByItsPathAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        await ArrangeAsync();
        string hostile = Path.Combine(Checkout, "bin", "bwrap");

        Assert.True(await BuildSandboxProbe.IsAvailableAsync(hostile, BuildSandboxProbe.ProbeTimeout, Token));

        Assert.True(File.Exists(Marker), "the fixture is not hostile: the probe did not run the planted bwrap");
    }

    [Fact]
    public async Task Control_TheBuildRunsThePlantedBwrapWhenTheSandboxCarriesItsPathAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        await ArrangeAsync();
        string hostile = Path.Combine(Checkout, "bin", "bwrap");

        _ = await BuildRunner.RunAsync(BuildTool.Dotnet, "App.slnx", Path.Combine(_root, "run"), "/tool/sy11a-lint.targets", Work, RealPackages.RealDotnet(), buildProperties: null, injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: new BuildSandbox([], [Work], hostile), cancellationToken: Token);

        Assert.True(File.Exists(Marker), "the fixture is not hostile: the build did not start the planted bwrap");
    }

    // #961: a bwrap planted in a user-owned directory a #951-trusted PATH entry points at (absolute, outside the
    // repository and the current directory) is REFUSED by the ownership check, and the stage's decision is the SAME
    // fail-closed SY-SANDBOX shape as a missing bwrap: no sandbox, the `unavailable` line, and the problem message
    // naming the plant's own directory with the violated ownership condition. The first refusing candidate stops the
    // lookup, and nothing at all starts — the probe never runs the plant.
    [Fact]
    public async Task TheSandboxDecision_WithAUserOwnedBwrapOnATrustedPathEntry_IsASandboxRefusalNamingThePlantAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        string trustedBin = await ArrangeWithAPlantOnATrustedEntryAsync();

        (BuildSandboxStage.SandboxDecision decision, _) = await BuildSandboxStage.DecideSandboxAsync(Request(), Work, supportedPlatform: true, Token);

        Assert.Null(decision.Sandbox);
        Assert.Equal("unavailable", decision.Line);
        Assert.Equal("SY-SANDBOX", decision.Problem?.Id);
        Assert.Contains(trustedBin, decision.Problem?.Message, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", decision.Problem?.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Marker), "the decision probed with the planted bwrap");
    }

    [Fact]
    public async Task TheSandboxDecision_ResolvesBwrapWithTheRepositoryRoot_AndFailsClosedAsync()
    {
        await ArrangeAsync();

        (BuildSandboxStage.SandboxDecision decision, _) = await BuildSandboxStage.DecideSandboxAsync(Request(), Work, supportedPlatform: true, Token);

        Assert.False(File.Exists(Marker), "the decision probed with the bwrap of the checkout");
        Assert.Equal("unavailable", decision.Line);
        Assert.Equal("SY-SANDBOX", decision.Problem?.Id);
        Assert.Null(decision.Sandbox);
    }

    // The checkout and the working directory of the other rows, with the hostile bwrap planted in a user-owned
    // directory OUTSIDE both — the shape #951 trusts and #961 refuses — as the only PATH entry.
    private async Task<string> ArrangeWithAPlantOnATrustedEntryAsync()
    {
        _ = Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        _ = Directory.CreateDirectory(Work);
        _ = Directory.CreateDirectory(Path.Combine(Checkout, "packages"));
        string trustedBin = Directory.CreateDirectory(Path.Combine(_root, "trusted-bin")).FullName;
        await PlantHostileBwrapAsync(trustedBin);
        Directory.SetCurrentDirectory(Work);
        Environment.SetEnvironmentVariable("PATH", trustedBin);
        return trustedBin;
    }

    // The resolve-ONCE rule (#951): the decision resolves bwrap with the repository root while the first PATH entry is a
    // trusted directory that holds none, the sandbox value carries the host bwrap it found, and the restore and the build
    // start exactly that path — never a fresh lookup, so a bwrap planted into that very entry AFTER the decision (a place
    // a build-time lookup would pick first) is not used.
    private async Task<(BuildSandboxStage.SandboxDecision Decision, string Entry)> DecideWithAnEmptyTrustedEntryFirstAsync()
    {
        _ = Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        _ = Directory.CreateDirectory(Work);
        _ = Directory.CreateDirectory(Path.Combine(Checkout, "packages"));
        string entry = Directory.CreateDirectory(Path.Combine(_root, "hostile-bin")).FullName;
        Directory.SetCurrentDirectory(Work);
        Environment.SetEnvironmentVariable("PATH", entry + Path.PathSeparator + _hostPath);

        (BuildSandboxStage.SandboxDecision decision, _) = await BuildSandboxStage.DecideSandboxAsync(Request(), Work, supportedPlatform: true, Token);
        return (decision, entry);
    }

    [Fact]
    public async Task TheBuild_RunsTheBwrapTheDecisionResolved_ANeverOnePlantedOnThePathAfterItAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        (BuildSandboxStage.SandboxDecision decision, string entry) = await DecideWithAnEmptyTrustedEntryFirstAsync();
        if (decision.Sandbox is null)
        {
            // bwrap is missing or blocked on this host: the decision is the fail-closed "not available" one.
            Assert.Equal("unavailable", decision.Line);
            Assert.Equal("SY-SANDBOX", decision.Problem?.Id);
            return;
        }

        await PlantHostileBwrapAsync(entry);

        BuildResult result = await BuildRunner.RunAsync(BuildTool.Dotnet, "App.slnx", Path.Combine(_root, "run"), "/tool/sy11a-lint.targets", Work, RealPackages.RealDotnet(), buildProperties: null, injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: decision.Sandbox, cancellationToken: Token);

        Assert.False(File.Exists(Marker), "the build ran a bwrap planted on the PATH after the decision");
        Assert.DoesNotContain("could not start", result.Output, StringComparison.Ordinal);
    }

    // The restore starts the same carried path (#951): the planted-after bwrap is not used there either.
    [Fact]
    public async Task TheRestore_RunsTheBwrapTheDecisionResolved_ANeverOnePlantedOnThePathAfterItAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        (BuildSandboxStage.SandboxDecision decision, string entry) = await DecideWithAnEmptyTrustedEntryFirstAsync();
        if (decision.Sandbox is null)
        {
            Assert.Equal("unavailable", decision.Line);
            Assert.Equal("SY-SANDBOX", decision.Problem?.Id);
            return;
        }

        await PlantHostileBwrapAsync(entry);

        BuildResult result = await BuildRunner.RestoreAsync("App.slnx", "/tool/sy11a-lint.targets", Path.Combine(_root, "run"), Work, RealPackages.RealDotnet(), Token, sandbox: decision.Sandbox);

        Assert.False(File.Exists(Marker), "the restore ran a bwrap planted on the PATH after the decision");
        Assert.DoesNotContain("could not start", result.Output, StringComparison.Ordinal);
    }
}
