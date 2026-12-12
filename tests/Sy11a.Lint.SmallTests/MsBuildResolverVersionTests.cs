using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// How the resolver reads <c>msbuild.exe -version</c> and applies the 17.8 floor. The process probe and the file-exists probe are fakes
/// and Program Files (x86) is unset, so only the PATH branch runs and nothing touches the host. The PATH hit sits under the fake
/// Program Files root <c>/pf</c>; the branch returns and probes its link-resolved form (no links here, so only normalised).
/// </summary>
public sealed class MsBuildResolverVersionTests
{
    private const string ProgramFiles = "/pf";

    private const string OnPath = "/pf/MSBuild/Current/Bin/MSBuild.exe";

    private static readonly MsBuildResolver.SystemProbe _windowsWithPathOnly =
        new(IsWindows: true, ProgramFilesX86: null, PathLookup: _ => OnPath) { ProgramFiles = ProgramFiles };

    private static string ResolvedRoot => ResolvedPath.Of("/pf/MSBuild/Current");

    private static string ResolvedExe => Path.Combine(ResolvedRoot, "Bin", "MSBuild.exe");

    private static MsBuildResolver.ProcessProbeAsync Prints(string output, int exitCode = 0) =>
        Ends(exitCode, output, string.Empty);

    private static MsBuildResolver.ProcessProbeAsync Ends(int exitCode, string standardOutput, string standardError) =>
        (_, _, _, _) => Task.FromResult(new MsBuildResolver.ProcessProbeOutcome(exitCode, standardOutput, standardError));

    private static MsBuildResolver.ProcessProbeAsync HonoursCancellation()
    {
        return (_, _, _, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new MsBuildResolver.ProcessProbeOutcome(0, "17.9.0", string.Empty));
        };
    }

    private static MsBuildResolver.ProcessProbeAsync Throws(Exception exception) =>
        (_, _, _, _) => throw exception;

    private static void AssertAccepted(MsBuildResolver.Result result)
    {
        Assert.Null(result.Refusal);
        Assert.Equal(ResolvedExe, result.MsBuildPath);
        Assert.Equal(ResolvedRoot, result.MsBuildRoot);
    }

    private static void AssertRefused(MsBuildResolver.Result result)
    {
        Assert.Null(result.MsBuildPath);
        Assert.NotNull(result.Refusal);
        Assert.Equal("SY-WORKSPACE", result.Refusal.Id);
        Assert.Contains("no usable msbuild found", result.Refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("17.8.3+5e36c52e5\n")]
    [InlineData("17.8\n")]
    [InlineData("17.8.\n")]
    [InlineData("17.8.0.0\n")]
    [InlineData("17.10.4+abc\r\nsecond line\n")]
    [InlineData("  18.0.1  \n")]
    [InlineData("17.9.5")]
    public async Task VersionAtOrAboveTheFloor_IsAcceptedAsync(string output)
        => AssertAccepted(await MsBuildResolver.LocateAsync(_windowsWithPathOnly, Prints(output), _ => true, TestContext.Current.CancellationToken));

    [Theory]
    [InlineData("17.7.9+abc\n")]
    [InlineData("17.7\n")]
    [InlineData("16.11.2\n")]
    [InlineData("17\n")]
    public async Task VersionBelowTheFloor_IsRefusedAsync(string output)
        => AssertRefused(await MsBuildResolver.LocateAsync(_windowsWithPathOnly, Prints(output), _ => true, TestContext.Current.CancellationToken));

    [Theory]
    [InlineData("")]
    [InlineData("   \n")]
    [InlineData("MSBuild version 17.9.0\n")]
    [InlineData("\n17.9.0\n")]
    [InlineData("17..8\n")]
    [InlineData("v17.9\n")]
    public async Task UnreadableVersionOutput_IsRefusedAsync(string output)
        => AssertRefused(await MsBuildResolver.LocateAsync(_windowsWithPathOnly, Prints(output), _ => true, TestContext.Current.CancellationToken));

    [Fact]
    public async Task ANonZeroExitCode_IsRefusedWhateverItPrintedAsync()
        => AssertRefused(await MsBuildResolver.LocateAsync(_windowsWithPathOnly, Prints("17.9.0\n", exitCode: 1), _ => true, TestContext.Current.CancellationToken));

    [Fact]
    public async Task AProbeThatTimedOut_IsRefusedAsync()
        => AssertRefused(await MsBuildResolver.LocateAsync(_windowsWithPathOnly, Ends(-1, string.Empty, "timed out after 2 minutes"), _ => true, TestContext.Current.CancellationToken));

    [Fact]
    public async Task AProbeThatCouldNotStart_IsRefusedAsync()
        => AssertRefused(await MsBuildResolver.LocateAsync(_windowsWithPathOnly, Throws(new System.ComponentModel.Win32Exception("not found")), _ => true, TestContext.Current.CancellationToken));

    [Fact]
    public async Task AProbeThatFailsWithAnIoError_IsRefusedAsync()
        => AssertRefused(await MsBuildResolver.LocateAsync(_windowsWithPathOnly, Throws(new IOException("locked")), _ => true, TestContext.Current.CancellationToken));

    [Fact]
    public async Task AProbeInAnInconsistentProcessState_IsRefusedAsync()
        => AssertRefused(await MsBuildResolver.LocateAsync(_windowsWithPathOnly, Throws(new InvalidOperationException("no process")), _ => true, TestContext.Current.CancellationToken));

    [Fact]
    public async Task ACancelledProbe_StopsTheRunInsteadOfFallingThroughAsync()
    {
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await MsBuildResolver.LocateAsync(_windowsWithPathOnly, HonoursCancellation(), _ => true, cts.Token));
    }

    [Fact]
    public async Task TheVersionProbe_AsksTheResolvedMsBuildForItsVersionWithoutBannerOrResponseFilesAsync()
    {
        ProbeRecorder recorder = new();

        _ = await MsBuildResolver.LocateAsync(_windowsWithPathOnly, recorder.Probe, _ => true, TestContext.Current.CancellationToken);

        Assert.Equal(ResolvedExe, recorder.FileName);
        Assert.NotNull(recorder.Arguments);
        Assert.Equal(["-version", "-nologo", "-noAutoResponse"], recorder.Arguments);
    }

    [Fact]
    public async Task AStrayMsBuildOnPath_IsRefusedByLayoutAndIsNeverAskedForItsVersionAsync()
    {
        ProbeRecorder recorder = new();
        MsBuildResolver.SystemProbe stray = new(IsWindows: true, ProgramFilesX86: null, PathLookup: _ => "/tools/msbuild.exe") { ProgramFiles = ProgramFiles };

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(stray, recorder.Probe, _ => true, TestContext.Current.CancellationToken);

        Assert.Equal(0, recorder.Calls);
        Assert.NotNull(result.Refusal);
        Assert.Contains("not in a layout the resolver recognises", result.Refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APathHitThatDoesNotExist_IsRefusedWithoutAProbeAsync()
    {
        ProbeRecorder recorder = new();

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(
            _windowsWithPathOnly, recorder.Probe, _ => false, TestContext.Current.CancellationToken);

        AssertRefused(result);
        Assert.Equal(0, recorder.Calls);
    }

    /// <summary>
    /// A version probe that prints 17.9.0 and remembers how often and with what it was called.
    /// </summary>
    private sealed class ProbeRecorder
    {
        public ProbeRecorder()
        {
            Probe = (fileName, arguments, _, _) =>
            {
                Calls++;
                FileName = fileName;
                Arguments = [.. arguments];
                return Task.FromResult(new MsBuildResolver.ProcessProbeOutcome(0, "17.9.0", string.Empty));
            };
        }

        public MsBuildResolver.ProcessProbeAsync Probe { get; }

        public int Calls { get; private set; }

        public string? FileName { get; private set; }

        public string[]? Arguments { get; private set; }
    }
}
