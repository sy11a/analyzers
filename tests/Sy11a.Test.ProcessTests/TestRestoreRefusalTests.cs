using System.Runtime.Versioning;
using Sy11a.Arch.Tests;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// #1369 S4-1b: what sy11a-test does when the gate cannot give its restore the sandbox. A host without bwrap (the PATH holds
/// git alone, GitOnlyPath), a decision without the restore's network programs, and a TMPDIR the gate refuses (outside /tmp and
/// $HOME, or relative, #1422; inside the repository, spelled there or reached through a link there, #1388) are each
/// SYT-PREFLIGHT with exit 2 - one SARIF problem for <c>check</c>, one stderr line for
/// <c>mutate</c> - before any restore: no repository code ran, no obj/ was written, and nothing is left in the TMPDIR. Never a
/// restore on the host, never a retry. Each row runs in this process over the fixture of <see cref="TestRestoreFixture"/>.
/// Linux only (decision 0009). Vacuity: on 3f0d7ebe1 the restore ran on the host whatever the host offered and the temp root
/// went under any TMPDIR: every row fails there (the restore ran, or the run went on).
/// </summary>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class TestRestoreRefusalTests : IDisposable
{
    private readonly TestRestoreFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string RanMarker => Path.Combine(_fixture.ProjectDirectory, "hook.ran");

    // The fixture committed with a restore-time hook that marks its run in the project, and for an affected `command` one
    // changed source, so the run goes the full way to its restore.
    private async Task ArrangeAsync(string command, string otherHook = "")
    {
        RestoreSandboxHost.SkipUnlessLinux();
        await _fixture.CommitRepositoryAsync(TestRestoreFixture.RestoreHook("Mark", $"echo ran > '{RanMarker}'") + otherHook);
        if (!IsAffected(command))
        {
            return;
        }

        _fixture.ChangeASource();
    }

    private static bool IsAffected(string command) => command.EndsWith("-affected", StringComparison.Ordinal);

    // `command` (check-full, check-affected, mutate-full or mutate-affected) in this process, asserted to exit 2: its one
    // SYT-PREFLIGHT text - the only SARIF problem of `check`, or the text of `mutate`'s one SYT-PREFLIGHT stderr line - after
    // the check that nothing was restored: no repository code ran and no obj/ was written.
    private async Task<string> RunRefusedAsync(string command)
    {
        int exitCode;
        string refusal;
        if (command.StartsWith("check", StringComparison.Ordinal))
        {
            (exitCode, string output, string report) = await _fixture.CheckAsync(IsAffected(command));
            (string id, refusal) = Assert.Single(TestRestoreFixture.ProblemsOf(report));
            Assert.True(id is "SYT-PREFLIGHT", output + report);
        }
        else
        {
            (exitCode, string[] lines) = await _fixture.MutateAsync(IsAffected(command));
            const string Label = "sy11a-test: SYT-PREFLIGHT: ";
            refusal = Assert.Single(lines, line => line.StartsWith(Label, StringComparison.Ordinal))[Label.Length..];
        }

        Assert.Equal(2, exitCode);
        Assert.False(File.Exists(RanMarker), "repository code ran: a restore started");
        Assert.False(Directory.Exists(Path.Combine(_fixture.ProjectDirectory, "obj")), "a restore ran: obj/ exists");
        return refusal;
    }

    // #1369 S4-1b row 7: no bwrap on any PATH entry (git alone): `check --full`, `check --affected`, `mutate --full` and
    // `mutate --affected` are SYT-PREFLIGHT with the restore sandbox's b2 text, exit 2, before any restore, and leave no run
    // folder in the TMPDIR. Vacuity: on 3f0d7ebe1 the restore ran on the host (hook.ran and obj/ exist).
    [Theory]
    [InlineData("check-full")]
    [InlineData("check-affected")]
    [InlineData("mutate-full")]
    [InlineData("mutate-affected")]
    public async Task NoBwrap_IsSytPreflightWithTheB2Text_BeforeAnyRestoreAsync(string command)
    {
        await ArrangeAsync(command);

        string refusal = await GitOnlyPath.RunWithAsync(_fixture.ProgramsFolder(), beforeExec: string.Empty, async () => await RunRefusedAsync(command));

        Assert.Equal(TestRestoreFixture.NoBwrapRefusal, refusal, StringComparer.Ordinal);
        Assert.Empty(TestRestoreFixture.GateFoldersIn(_fixture.Tmp));
    }

    // #1369 S4-1b row 8, #1438 part b fail closed: a decision with a bwrap but without the restore's network programs (the
    // row's own made decision, TestSandboxDecision's seam: a bwrap, no network programs, no packages) refuses the restore with the d1
    // text, SYT-PREFLIGHT on `mutate`'s line with exit 2; the restore never started and no restore directory is left.
    // Vacuity: on 3f0d7ebe1 TestRestore and TestSandboxDecision do not exist (the class does not compile).
    [Fact]
    public async Task ADecisionWithoutNetworkPrograms_IsSytPreflightWithTheD1Text_AndNothingRunsAsync()
    {
        await ArrangeAsync("mutate-full");
        using TestSandboxDecision sandbox = new(_fixture.Repository, new ToolSandboxDecision("/usr/bin/bwrap", Network: null, Refusal: null), packages: null);
        Assert.Null(await sandbox.PrepareAsync(Token));

        TestRestoreOutcome? outcome = await TestRestore.RunAsync(_fixture.Solution, _fixture.Repository, sandbox, DotnetHost.Resolve(), Token);

        TestRestoreOutcome refused = Assert.IsType<TestRestoreOutcome>(outcome);
        (int exitCode, string stderr) = await StderrCapture.RunAsync(
            async () => await AffectedContextFailure.OfRestore(refused, changeSet: null, findings: null).WriteStderrLineAndExitAsync());
        Assert.Null(refused.Failed);
        Assert.Equal(ToolRestoreRun.RefusalPrefix + RestoreNetwork.MissingProgramsMessage, refused.SandboxRefusal, StringComparer.Ordinal);
        Assert.Equal(2, exitCode);
        Assert.Equal($"sy11a-test: SYT-PREFLIGHT: {refused.SandboxRefusal}{Environment.NewLine}", stderr, StringComparer.Ordinal);
        Assert.False(File.Exists(RanMarker), "repository code ran: a restore started");
        Assert.DoesNotContain(TestRestoreFixture.GateFoldersIn(_fixture.Tmp), entry => entry.StartsWith("sy11a-test-restore-", StringComparison.Ordinal));
    }

    // #1369 S4-1b row 9: a TMPDIR the gate refuses - relative, or resolving outside /tmp and $HOME - is SYT-PREFLIGHT with the
    // a1 text, exit 2, for every command, before the run's temp root, its change set or its restore: the report holds no change
    // set and nothing is created under that TMPDIR. Since 53b149a64 the temp root goes through AffectedTempRoot.TryCreateOutside,
    // so the texts name the repository as the place to keep TMPDIR out of (#1388). The outside row needs a folder outside both
    // areas, which a test root under /tmp does not give (then it skips). Vacuity: on 3f0d7ebe1 the temp root went under any
    // TMPDIR and the run restored.
    [Theory]
    [InlineData("relative", "check-full")]
    [InlineData("relative", "check-affected")]
    [InlineData("relative", "mutate-full")]
    [InlineData("relative", "mutate-affected")]
    [InlineData("outside", "check-full")]
    [InlineData("outside", "check-affected")]
    [InlineData("outside", "mutate-full")]
    [InlineData("outside", "mutate-affected")]
    public async Task ATmpdirTheGateRefuses_IsSytPreflightWithTheA1Text_BeforeTheRunAsync(string tmpdir, string command)
    {
        await ArrangeAsync(command);
        string outside = Directory.CreateDirectory(Path.Combine(_fixture.Root, "outside")).FullName;
        Assert.SkipWhen(
            tmpdir is "outside" && outside.StartsWith(TestRestoreFixture.RealPathOf("/tmp") + "/", StringComparison.Ordinal),
            "the test root lies under /tmp, so no folder a test can create lies outside both of the gate's temp areas");
        string relative = "sy11a-test-1369-relative-" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable("TMPDIR", tmpdir is "relative" ? relative : outside);
        string spelled = Path.GetTempPath();

        string refusal = await RunRefusedAsync(command);

        if (tmpdir is "relative")
        {
            Assert.Equal(
                $"the temp directory {spelled} (TMPDIR) is not an absolute path; the gate does not create its own run tree under a spelling whose place depends on the working directory, so it refuses the run; set TMPDIR to a plain absolute directory outside the repository (decision 0009, #1388)",
                refusal,
                StringComparer.Ordinal);
            Assert.False(Directory.Exists(Path.GetFullPath(relative)), "a folder was created under the relative TMPDIR");
        }
        else
        {
            Assert.StartsWith($"the temp directory {spelled} (TMPDIR) resolves to {outside}, which lies neither at or under /tmp nor at or under $HOME;", refusal, StringComparison.Ordinal);
            Assert.EndsWith("(decision 0009, #1388, #1422)", refusal, StringComparison.Ordinal);
            Assert.Empty(TestRestoreFixture.LeftIn(outside));
        }

        if (!command.StartsWith("check", StringComparison.Ordinal))
        {
            return;
        }

        Assert.False(TestRestoreFixture.PropertiesOf(await File.ReadAllTextAsync(_fixture.OutputPath, Token)).TryGetProperty("sy11a.changedFiles", out _));
    }

    // #1369 S4-1b, the review's MAJOR 1: a repository under /tmp with TMPDIR inside it. The restore sandbox binds the
    // repository writable over its own /tmp tmpfs, so a temp root there would be open to restore-time repository code (F2).
    // Every command is SYT-PREFLIGHT, exit 2, with the inside-the-repository text, before any restore, and nothing is left
    // under that TMPDIR (the temp root made there is removed again). Vacuity: on 53b149a64^ the temp root was made inside
    // the repository and the run restored (hook.ran and obj/ exist).
    [Theory]
    [InlineData("check-full")]
    [InlineData("check-affected")]
    [InlineData("mutate-full")]
    [InlineData("mutate-affected")]
    public async Task ATmpdirInsideTheRepository_IsSytPreflightBeforeAnyRestore_AndLeavesNothingThereAsync(string command)
    {
        _fixture.PlaceRepositoryUnderTmp();
        await ArrangeAsync(command);
        string tmpdir = UseATmpdirInsideTheRepository();

        await AssertRefusedInsideTheRepositoryAsync(command, tmpdir);
    }

    // #1369 S4-1b, the review's MAJOR 1, F2 for that layout: restore-time code would plant a test-facts file into the graph
    // folder of every `sy11a-test-*` folder under the TMPDIR inside the repository. `check --full` is refused before its
    // restore, so the plant never runs: SYT-PREFLIGHT, no planted project in the report, nothing under the TMPDIR. Vacuity: on
    // 53b149a64^ the temp root lay in the repository's writable bind, the plant landed and `Planted.Tests` was selected.
    [Fact]
    public async Task APlantIntoATmpdirInsideTheRepository_IsRefusedBeforeAnyRestoreAsync()
    {
        _fixture.PlaceRepositoryUnderTmp();
        string tmpdir = Path.Combine(_fixture.Repository, "tmp");
        string planted = Path.Combine(_fixture.Repository, "src", "Planted.Tests", "Planted.Tests.csproj");
        string plant = $"for d in '{tmpdir}'/sy11a-test-*/; do (mkdir -p \"${{d}}graph\" && {{ echo 'project={planted}'; echo 'isTestProject=true'; echo 'tier=small'; }} > \"${{d}}graph/planted.test.txt\") 2>/dev/null; done; true";
        await ArrangeAsync("check-full", TestRestoreFixture.RestoreHook("Plant", plant));
        Assert.Equal(tmpdir, UseATmpdirInsideTheRepository(), StringComparer.Ordinal);

        await AssertRefusedInsideTheRepositoryAsync("check-full", tmpdir);

        Assert.DoesNotContain("Planted.Tests", await File.ReadAllTextAsync(_fixture.OutputPath, Token), StringComparison.Ordinal);
    }

    // #1369 S4-1b, the review's MAJOR 1 (#1388): a TMPDIR that resolves outside the repository but is spelled through a link
    // in it, or reached through a link hop in it (TMPDIR -> <repo>/hop -> a folder under /tmp), is refused with its spelling
    // or link-hop text: sandboxed repository code could repoint that link to a forged run tree. SYT-PREFLIGHT, exit 2, and the
    // temp root made under the resolved folder is removed again. Vacuity: on 53b149a64^ the TMPDIR was admitted and the run
    // restored.
    [Theory]
    [InlineData("spelled", "check-affected")]
    [InlineData("spelled", "mutate-full")]
    [InlineData("hop", "check-affected")]
    [InlineData("hop", "mutate-full")]
    public async Task ATmpdirThroughALinkInsideTheRepository_IsSytPreflightWithItsLinkRefusalAsync(string layout, string command)
    {
        _fixture.PlaceRepositoryUnderTmp();
        await ArrangeAsync(command);
        string real = Directory.CreateDirectory(Path.Combine(_fixture.Tmp, "real")).FullName;
        string inRepository = Directory.CreateSymbolicLink(Path.Combine(_fixture.Repository, layout is "hop" ? "hop" : "tmp-link"), real).FullName;
        string spelled = layout is "hop" ? Directory.CreateSymbolicLink(Path.Combine(_fixture.Tmp, "via"), inRepository).FullName : inRepository;
        Environment.SetEnvironmentVariable("TMPDIR", spelled);

        string refusal = await RunRefusedAsync(command);

        string tmpdir = Path.GetTempPath();
        Assert.StartsWith(
            layout is "hop"
                ? $"the temp directory {tmpdir} (TMPDIR) resolves through the link {inRepository}, which is or lies under the repository "
                : $"the temp directory {tmpdir} (TMPDIR) is spelled at or under the repository ",
            refusal,
            StringComparison.Ordinal);
        Assert.EndsWith("set TMPDIR to a plain absolute directory outside the repository (decision 0009, #1388)", refusal, StringComparison.Ordinal);
        Assert.Empty(TestRestoreFixture.LeftIn(real));
    }

    // #1369 S4-1b (864488caf): on the sandboxed platform a TMPDIR that does not exist - absolute, under /tmp, so it passes the
    // #1422 and #1388 checks - is SYT-PREFLIGHT with the #1384 text, exit 2, before any restore, and the gate creates neither
    // the TMPDIR nor anything in it. Vacuity: on 864488caf^ the temp root's parents were created (the missing TMPDIR with
    // them) and the run restored.
    [Theory]
    [InlineData("check-full")]
    [InlineData("mutate-full")]
    public async Task AMissingTmpdir_IsSytPreflightWithTheCannotBeCreatedText_AndCreatesItNotAsync(string command)
    {
        await ArrangeAsync(command);
        string missing = Path.Combine(_fixture.Tmp, "missing");
        Environment.SetEnvironmentVariable("TMPDIR", missing);

        string refusal = await RunRefusedAsync(command);

        Assert.StartsWith($"the run's temp root cannot be created in the temp folder {missing}", refusal, StringComparison.Ordinal);
        Assert.EndsWith(": it does not exist or is not a directory (decision 0009, #1384)", refusal, StringComparison.Ordinal);
        Assert.False(Directory.Exists(missing), "the gate created the missing TMPDIR");
    }

    // #1519: the run's other folders still name sy11a-test's sandboxes in their TMPDIR refusals: the restore directory
    // (ToolSandboxPlan.CreateRunDirectory with TestSandboxDecision.Sandboxes, as ToolRestoreRun creates it for sy11a-test's
    // packages) under a relative TMPDIR says to keep TMPDIR outside "the folders the sandboxes of sy11a-test bind writable",
    // never the arch's sandboxes. Vacuity: on 3f0d7ebe1 CreateRunDirectory had no `sandboxes` and named the arch's sandboxes.
    [Fact]
    public void ARunDirectoryUnderARelativeTmpdir_NamesTheSandboxesOfSy11aTest()
    {
        RestoreSandboxHost.SkipUnlessLinux();
        Environment.SetEnvironmentVariable("TMPDIR", "sy11a-test-1519-relative");

        string message = Assert.Throws<BuildSandboxException>(() => ToolSandboxPlan.CreateRunDirectory("sy11a-test-restore-", TestSandboxDecision.Sandboxes)).Message;

        Assert.Equal(
            $"the temp directory {Path.GetTempPath()} (TMPDIR) is not an absolute path; the gate does not create its own run tree under a spelling whose place depends on the working directory, so it refuses the run; set TMPDIR to a plain absolute directory outside the folders the sandboxes of sy11a-test bind writable (decision 0009)",
            message,
            StringComparer.Ordinal);
    }

    // TMPDIR at a plain folder `tmp` inside the repository (created after its commit, so it is no change): its path.
    private string UseATmpdirInsideTheRepository()
    {
        string tmpdir = Directory.CreateDirectory(Path.Combine(_fixture.Repository, "tmp")).FullName;
        Environment.SetEnvironmentVariable("TMPDIR", tmpdir);
        return tmpdir;
    }

    // `command` refused (RunRefusedAsync) with the inside-the-repository refusal of the run's temp root
    // (CommonSteps.CreateTempRoot) under `tmpdir`, and nothing left there.
    private async Task AssertRefusedInsideTheRepositoryAsync(string command, string tmpdir)
    {
        string refusal = await RunRefusedAsync(command);

        Assert.StartsWith($"the temporary directory {Path.Combine(tmpdir, "sy11a-test-")}", refusal, StringComparison.Ordinal);
        Assert.Contains($" lies inside the repository {_fixture.Repository}, which the restore sandbox binds writable, ", refusal, StringComparison.Ordinal);
        Assert.EndsWith("so restore-time repository code could plant the run's graph facts there; set TMPDIR to a directory outside the repository (decision 0009, #1388)", refusal, StringComparison.Ordinal);
        Assert.Empty(TestRestoreFixture.LeftIn(tmpdir));
    }
}
