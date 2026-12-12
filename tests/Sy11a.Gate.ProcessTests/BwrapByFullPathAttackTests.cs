using System.Diagnostics;
using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The sandbox is never a program of the checkout (#951): a <c>bwrap</c> committed in the repository under check and reached
/// through an in-checkout, empty or relative PATH entry would BE the sandbox. Each row plants a hostile <c>bwrap</c> (or
/// <c>true</c>) that leaves a marker when it runs, sets the process PATH to the hostile entry before the host's own PATH, and
/// calls the production entry points: <see cref="BuildSandboxProbe.ResolveBubblewrap"/> with
/// <see cref="BuildSandboxProbe.IsAvailableAsync(string, TimeSpan, CancellationToken)"/> and the sandboxed
/// <see cref="BuildProcess.RunAsync(string, IReadOnlyList{string}, string, IEnumerable{KeyValuePair{string, string}}?, BuildSandbox?, CancellationToken)"/>,
/// whose sandbox carries the bwrap full path the sandbox decision resolved once. The control of each row starts the bare name
/// and shows the fixture is hostile. With no trusted bwrap the answer is "not available" and a could-not-start result, never
/// the hostile run. The PATH and the current directory are process wide and are put back. Unix only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class BwrapByFullPathAttackTests : IDisposable
{
    private const string CouldNotStart = "could not start";

    private readonly ProcessStateScope _state = new();

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-bwrap-atk-").FullName);

    private readonly string _hostPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

    public static TheoryData<string> Entries => ["checkout-bin", "empty", "relative"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Checkout => Path.Combine(_base, "checkout");

    private string Marker => Path.Combine(_base, "hostile-ran");

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_base);
    }

    private static void PlantHostile(string directory, string name, string marker)
    {
        _ = Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, "#!/bin/sh\n: > '" + marker + "'\nexit 0\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // The candidates the fixture expects of ResolveTrueExecutable: /usr/bin/true first, else /bin/true, else null.
    private static string? ExpectedTrueExecutable()
    {
        if (File.Exists("/usr/bin/true"))
        {
            return "/usr/bin/true";
        }

        return File.Exists("/bin/true") ? "/bin/true" : null;
    }

    // The checkout, the hostile program planted where the entry leads, the current directory set the way the entry needs, and
    // the process PATH: the entry first, then the host's own PATH unless the row asks for the entry alone.
    private void Arrange(string program, string entryKind, bool withHostPath)
    {
        _ = PlantedGit.CreateRepository(_base, "checkout");
        string directory = string.Equals(entryKind, "checkout-bin", StringComparison.Ordinal) ? Path.Combine(Checkout, "bin") : Checkout;
        if (string.Equals(entryKind, "relative", StringComparison.Ordinal))
        {
            directory = Path.Combine(Checkout, "bin");
        }

        PlantHostile(directory, program, Marker);
        string entry = entryKind switch
        {
            "checkout-bin" => Path.Combine(Checkout, "bin"),
            "empty" => string.Empty,
            _ => "bin",
        };
        Directory.SetCurrentDirectory(string.Equals(entryKind, "checkout-bin", StringComparison.Ordinal) ? _base : Checkout);
        Environment.SetEnvironmentVariable("PATH", withHostPath ? entry + Path.PathSeparator + _hostPath : entry);
    }

    private static async Task StartBareAsync(string name, string workingDirectory)
    {
        ProcessStartInfo startInfo = new(name)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("the bare name did not start");
        await process.WaitForExitAsync(Token);
    }

    // The probe's answer on the clean host PATH, before a row narrows it: resolve the bwrap the way the sandbox decision
    // does (#951's lookup with #961's ownership check), then probe exactly the path the resolution answered. A host with
    // no trusted, root-owned bwrap answers false.
    private async Task<bool> BaselineProbeAsync()
    {
        Environment.SetEnvironmentVariable("PATH", _hostPath);
        Directory.SetCurrentDirectory(_base);
        _ = PlantedGit.CreateRepository(_base, "checkout");
        SandboxProgramResolution bubblewrap = BuildSandboxProbe.ResolveBubblewrap(Checkout);
        return bubblewrap.Path is { } path && await BuildSandboxProbe.IsAvailableAsync(path, BuildSandboxProbe.ProbeTimeout, Token);
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task Control_TheBareBwrapNameStartsTheHostileOneAsync(string entryKind)
    {
        Arrange("bwrap", entryKind, withHostPath: true);

        await StartBareAsync("bwrap", Checkout);

        Assert.True(File.Exists(Marker), "the fixture is not hostile: the bare name did not find the planted bwrap");
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task TheProbe_StartsNoHostileBwrap_AndAnswersLikeTheCleanPathAsync(string entryKind)
    {
        bool baseline = await BaselineProbeAsync();
        Arrange("bwrap", entryKind, withHostPath: true);

        SandboxProgramResolution bubblewrap = BuildSandboxProbe.ResolveBubblewrap(Checkout);
        bool available = bubblewrap.Path is { } path && await BuildSandboxProbe.IsAvailableAsync(path, BuildSandboxProbe.ProbeTimeout, Token);

        Assert.False(File.Exists(Marker), "the probe ran the bwrap of the checkout");
        Assert.Equal(baseline, available);
    }

    // No trusted PATH entry holds bwrap: the resolve answers no path — the decision's "not available" (#951) — and
    // nothing at all is started. Not a refusal (#961): both members of the resolution are null.
    [Theory]
    [MemberData(nameof(Entries))]
    public void TheProbe_WithNoTrustedBwrap_IsNotAvailableAndStartsNothing(string entryKind)
    {
        Arrange("bwrap", entryKind, withHostPath: false);

        SandboxProgramResolution bubblewrap = BuildSandboxProbe.ResolveBubblewrap(Checkout);

        Assert.Null(bubblewrap.Path);
        Assert.Null(bubblewrap.Refused);
        Assert.False(File.Exists(Marker), "the probe ran the bwrap of the checkout");
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task Control_TheBareTrueNameStartsTheHostileOneAsync(string entryKind)
    {
        Arrange("true", entryKind, withHostPath: true);

        await StartBareAsync("true", Checkout);

        Assert.True(File.Exists(Marker), "the fixture is not hostile: the bare name did not find the planted true");
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task TheProbesInnerTrue_IsNeverTheOneOfTheCheckoutAsync(string entryKind)
    {
        bool baseline = await BaselineProbeAsync();
        Arrange("true", entryKind, withHostPath: true);

        SandboxProgramResolution bubblewrap = BuildSandboxProbe.ResolveBubblewrap(Checkout);
        bool available = bubblewrap.Path is { } path && await BuildSandboxProbe.IsAvailableAsync(path, BuildSandboxProbe.ProbeTimeout, Token);

        Assert.False(File.Exists(Marker), "the probe's sandbox ran the true of the checkout");
        Assert.Equal(baseline, available);
    }

    // The probes' inner `true` (#951): the fixed candidates /usr/bin/true then /bin/true — the first that exists — never a
    // PATH lookup. A hostile `true` planted in a TRUSTED PATH directory, ahead of the host's own entries, is not the one the
    // probe sandbox runs either: it would leave the marker.
    [Theory]
    [MemberData(nameof(Entries))]
    public async Task TheProbesInnerTrue_IsTheFixedCandidate_NeverOneFromThePathAsync(string entryKind)
    {
        bool baseline = await BaselineProbeAsync();
        Arrange("true", entryKind, withHostPath: true);
        string trusted = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sy11a-true-atk-" + Guid.NewGuid().ToString("N"))).FullName;
        PlantHostile(trusted, "true", Marker);
        Environment.SetEnvironmentVariable("PATH", trusted + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? string.Empty));
        try
        {
            Assert.Equal(ExpectedTrueExecutable(), BuildSandboxProbe.ResolveTrueExecutable());

            SandboxProgramResolution bubblewrap = BuildSandboxProbe.ResolveBubblewrap(Checkout);
            bool available = bubblewrap.Path is { } path && await BuildSandboxProbe.IsAvailableAsync(path, BuildSandboxProbe.ProbeTimeout, Token);

            Assert.False(File.Exists(Marker), "the probe's sandbox ran a true from the PATH");
            Assert.Equal(baseline, available);
        }
        finally
        {
            Directory.Delete(trusted, recursive: true);
        }
    }

    // The sandboxed build starts the bwrap full path the sandbox value carries (#951): the one the sandbox decision
    // resolved before any repository code ran. A path whose file vanished since the decision is the could-not-start
    // answer, never a fall back to a bare-name lookup that the hostile entry of the row could satisfy. The fake dotnet
    // lives in the sandbox's writable work directory, so the closed tmpfs on /tmp hides it nowhere.
    private async Task<BuildProcessResult> SandboxedRunAsync(string bubblewrapPath)
    {
        string work = Directory.CreateDirectory(Path.Combine(_base, "run")).FullName;
        string dotnet = Path.Combine(work, "fake-dotnet");
        await File.WriteAllTextAsync(dotnet, "#!/bin/sh\nexit 0\n", Token);
        File.SetUnixFileMode(dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return await BuildProcess.RunAsync(dotnet, ["build"], work, environment: null, new BuildSandbox([], [work], bubblewrapPath), Token);
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task TheSandboxedBuild_WithABwrapThatVanishedSinceTheDecision_CouldNotStart_AndRunsNoHostileOneAsync(string entryKind)
    {
        Arrange("bwrap", entryKind, withHostPath: false);

        BuildProcessResult result = await SandboxedRunAsync(Path.Combine(_base, "vanished", "bwrap"));

        Assert.False(File.Exists(Marker), "the build ran the bwrap of the checkout");
        Assert.Equal(2, result.ExitCode);
        Assert.Contains(CouldNotStart, result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public async Task TheSandboxedBuild_WithATrustedBwrapBehindTheHostileEntry_RunsNoHostileOneAsync(string entryKind)
    {
        Arrange("bwrap", entryKind, withHostPath: true);
        string? trusted = BuildSandboxProbe.ResolveBubblewrap(Checkout).Path;
        Assert.SkipUnless(trusted is not null, "this host holds no trusted bwrap behind the hostile entry");

        BuildProcessResult result = await SandboxedRunAsync(trusted);

        Assert.False(File.Exists(Marker), "the build ran the bwrap of the checkout: " + result.Output);
    }

    // #961: a bwrap planted in a user-owned directory a #951-trusted PATH entry points at is REFUSED by the ownership
    // check — the first refusing candidate stops the lookup, so the root-owned bwrap on the later host entries never
    // wins, the probe has no path to start (the decision's "not available"), and nothing at all runs. The sandboxed
    // build starts only a path the resolution answered; the same plant made unstartable (its execute bit dropped) shows
    // the run-level answer for a candidate like that: could-not-start, never a fall back to the bare name the hostile
    // PATH could satisfy. Linux only: the ownership check reads Linux's libc stat.
    [Fact]
    public async Task TheProbeAndTheSandboxedRun_WithAUserOwnedBwrapOnATrustedEntry_RefuseBeforeAnythingRunsAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the sandbox-program owner check is Linux only");
        _ = PlantedGit.CreateRepository(_base, "checkout");
        string plant = PlantHostileExecutable();
        Directory.SetCurrentDirectory(Checkout);
        Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(plant) + Path.PathSeparator + _hostPath);

        SandboxProgramResolution resolution = BuildSandboxProbe.ResolveBubblewrap(Checkout);

        Assert.Null(resolution.Path);
        Assert.NotNull(resolution.Refused);
        Assert.Contains(Path.GetDirectoryName(plant)!, resolution.Refused, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", resolution.Refused, StringComparison.Ordinal);
        bool available = resolution.Path is { } path && await BuildSandboxProbe.IsAvailableAsync(path, BuildSandboxProbe.ProbeTimeout, Token);
        Assert.False(available, "the decision must treat the refused candidate as no sandbox available");
        Assert.False(File.Exists(Marker), "the probe or the build started the planted bwrap");

        File.SetUnixFileMode(plant, UnixFileMode.UserRead);
        BuildProcessResult result = await SandboxedRunAsync(plant);

        Assert.False(File.Exists(Marker), "the sandboxed build started the planted bwrap: " + result.Output);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains(CouldNotStart, result.Output, StringComparison.Ordinal);
    }

    // #972, the per-guard rows. Each hands the production entry a sandbox program that is NOT fully qualified - the bare name
    // the hostile entry of the row would satisfy through the kernel's PATH search, or a path relative to the current
    // directory (the checkout) - with the hostile bwrap in place. The guard answers the rule: no start, no marker. Reverting
    // the guard starts (or, at the shared factory, throws on) the bare name, so each row fails.
    public static TheoryData<string, string> NotFullyQualifiedPrograms { get; } = new()
    {
        { "checkout-bin", "bwrap" },
        { "empty", "bwrap" },
        { "relative", "bwrap" },
        { "relative", "bin/bwrap" },
    };

    // BuildSandboxProbe.IsAvailableAsync's full-path rule: a program that is not fully qualified is "no sandbox available"
    // (false), never a start.
    [Theory]
    [MemberData(nameof(NotFullyQualifiedPrograms))]
    public async Task TheProbe_WithAProgramThatIsNotFullyQualified_IsNotAvailable_AndStartsNothingAsync(string entryKind, string program)
    {
        Arrange("bwrap", entryKind, withHostPath: true);

        bool available = await BuildSandboxProbe.IsAvailableAsync(program, BuildSandboxProbe.ProbeTimeout, Token);

        Assert.False(available);
        Assert.False(File.Exists(Marker), "the probe started the bwrap the bare name found");
    }

    // BuildSandboxProbe.SupportsTmpOverlay's guard: false, never a throw and never a start.
    [Theory]
    [MemberData(nameof(NotFullyQualifiedPrograms))]
    public void TheTmpOverlaySupportProbe_WithAProgramThatIsNotFullyQualified_AnswersFalse_AndStartsNothing(string entryKind, string program)
    {
        Arrange("bwrap", entryKind, withHostPath: true);

        bool supported = BuildSandboxProbe.SupportsTmpOverlay(program);

        Assert.False(supported);
        Assert.False(File.Exists(Marker), "the overlay support probe started the bwrap the bare name found");
    }

    // BuildSandboxProbe.TmpOverlayProbeSucceeds's guard: the same answer for the probe that mounts the overlay.
    [Theory]
    [MemberData(nameof(NotFullyQualifiedPrograms))]
    public void TheTmpOverlayMountProbe_WithAProgramThatIsNotFullyQualified_AnswersFalse_AndStartsNothing(string entryKind, string program)
    {
        Arrange("bwrap", entryKind, withHostPath: true);
        string overlay = Directory.CreateDirectory(Path.Combine(_base, "overlay")).FullName;

        bool succeeded = BuildSandboxProbe.TmpOverlayProbeSucceeds(program, overlay);

        Assert.False(succeeded);
        Assert.False(File.Exists(Marker), "the overlay mount probe started the bwrap the bare name found");
    }

    // BuildProcess.RunSandboxedAsync's refusal: a sandbox whose BubblewrapPath is a bare (or relative) name is the
    // could-not-start result - exit 2, the message names the rule - never a start of the hostile bwrap and never a throw.
    [Theory]
    [MemberData(nameof(NotFullyQualifiedPrograms))]
    public async Task TheSandboxedBuild_WithABwrapPathThatIsNotFullyQualified_CouldNotStart_NamingTheRuleAsync(string entryKind, string program)
    {
        Arrange("bwrap", entryKind, withHostPath: true);

        BuildProcessResult result = await SandboxedRunAsync(program);

        Assert.False(File.Exists(Marker), "the build ran the bwrap the bare name found");
        Assert.Equal(2, result.ExitCode);
        Assert.Contains(CouldNotStart, result.Output, StringComparison.Ordinal);
        Assert.Contains("not a fully qualified path", result.Output, StringComparison.Ordinal);
        Assert.Contains(program, result.Output, StringComparison.Ordinal);
    }

    // The inner dotnet of the sandboxed path (RefuseUnqualifiedPrograms' second rule): a relative dotnet is the same
    // could-not-start answer, before anything is built or started - the bwrap path is fully qualified and never reached.
    // A WORDING row: it pins the refusal's message, not a planted program (no dotnet is planted and the bwrap never
    // starts - the inner-dotnet rule fires before any start).
    [Fact]
    public async Task TheSandboxedBuild_WithADotnetThatIsNotFullyQualified_CouldNotStart_NamingTheRuleAsync()
    {
        string work = Directory.CreateDirectory(Path.Combine(_base, "run")).FullName;

        BuildProcessResult result = await BuildProcess.RunAsync(
            "dotnet",
            ["build"],
            work,
            environment: null,
            new BuildSandbox([], [work], Path.Combine(_base, "never-started", "bwrap")),
            Token);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains(CouldNotStart, result.Output, StringComparison.Ordinal);
        Assert.Contains("sandboxed dotnet program is not a fully qualified path", result.Output, StringComparison.Ordinal);
    }

    // The hostile plant of the #961 row: an executable bwrap script in a user-owned absolute directory outside the
    // repository and the current directory — trusted per #951, exactly the plant the ownership check exists to refuse.
    private string PlantHostileExecutable()
    {
        string bin = Directory.CreateDirectory(Path.Combine(_base, "plant-bin")).FullName;
        string path = Path.Combine(bin, "bwrap");
        File.WriteAllText(path, "#!/bin/sh\n: > '" + Marker + "'\nexit 0\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }
}
