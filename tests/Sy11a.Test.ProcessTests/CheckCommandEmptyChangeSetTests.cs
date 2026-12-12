using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Arch.Tests;
using Sy11a.Cli.SmallTests;
using Sy11a.Gate.Affected;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Tests;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// #1368 C3 and #1372: `sy11a-test check --affected` in this process, on a real git repository whose only project cannot be
// loaded (`<Project><Broken`), so a run that reaches the restore fails with SY-BUILD and exit 2. An empty change set writes
// the nothing-affected report before the restore and the graph read: exit 0; on a loadable fixture its SARIF, the Markdown
// on stdout and the stderr are byte-equal to the full path's, run for real (restore, graph read, selection). The untracked
// output of an earlier run under artifacts/sy11a-test/ is not a change; a tracked file there and every other artifacts path
// still are.
// `mutate --affected` keeps today's order: it still restores on an empty change set. The rows redirect the console and one
// sets PATH, so the class runs in the serial console collection. Since #1369 S4-1b the restore runs in the gate's
// tool restore sandbox under the run's lazy decision (TestSandboxDecision): the rows that reach the restore skip on a host
// without a trusted, working bwrap, setpriv, unshare and pasta (RestoreSandboxHost), and the empty change set stays exit 0
// on a host without bwrap, because nothing decides before the restore.
[Collection(ConsoleCollection.Name)]
public sealed class CheckCommandEmptyChangeSetTests : IAsyncLifetime
{
    private const string RestoreFailedPrefix = "the restore failed";

    private readonly TempDirectory _temp = new();

    private string Repository => _temp.Combine("repo");

    private string Solution => _temp.Combine("repo", "Fixture.slnx");

    private string OutputPath => _temp.Combine("out", "check.sarif");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await Git.InitAsync(Repository);
        _ = _temp.WriteFile("repo/Fixture.slnx", "<Solution>\n  <Project Path=\"src/Lib.Tests/Lib.Tests.csproj\" />\n</Solution>\n");
        _ = _temp.WriteFile("repo/src/Lib.Tests/Lib.Tests.csproj", "<Project><Broken");
        _ = _temp.WriteFile("repo/src/Lib.Tests/LibTests.cs", "namespace Lib.Tests { public static class Marker { } }\n");
        await InProcessRun.CommitAllAsync(Repository, "base");
    }

    public ValueTask DisposeAsync()
    {
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }

    // A clean tree against HEAD: no restore (the broken project would fail it), the nothing-affected report, exit 0.
    [Fact]
    public async Task EmptyChangeSet_WritesTheNothingAffectedReportWithoutARestoreAsync()
    {
        using JsonDocument report = await NothingAffectedReportAsync();

        Assert.Empty(ProblemIdsOf(report));
        Assert.DoesNotContain(RestoreFailedPrefix, report.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    // Not circular: on a fixture the restore and the graph read CAN load, the full path of an empty change set is run for real
    // (the shared preparation without the short-circuit, as `mutate` asks for it: the restore, the graph read, then check's
    // own selection step, whose Nothing exit writes the report), and its SARIF, stdout and stderr are byte-equal to the
    // short-circuit's.
    [Fact]
    public async Task EmptyChangeSet_OnALoadableFixture_IsByteEqualToTheFullPathRunForRealAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(Repository);
        string repository = _temp.Combine("loadable");
        await Git.InitAsync(repository);
        _ = _temp.WriteFile("loadable/Fixture.slnx", "<Solution>\n  <Project Path=\"src/Lib.Tests/Lib.Tests.csproj\" />\n</Solution>\n");
        _ = _temp.WriteFile("loadable/src/Lib.Tests/Lib.Tests.csproj", GraphReadRepository.ProjectXml(GraphReadRepository.SmallTestProperties));
        _ = _temp.WriteFile("loadable/src/Lib.Tests/LibTests.cs", "namespace Lib.Tests { public static class Marker { } }\n");
        _ = _temp.WriteFile("loadable/.gitignore", "bin/\nobj/\n");
        await InProcessRun.CommitAllAsync(repository, "base");
        string solution = Path.Combine(repository, "Fixture.slnx");

        (int shortExit, string shortStdout, string shortStderr, string shortSarif) = await InProcessRun.CheckAsync(solution, OutputPath, affected: true, baseRef: "HEAD");
        File.Delete(OutputPath);
        (int fullExit, string fullStdout, string fullStderr) = await RunFullPathOfAnEmptyChangeSetAsync(solution, repository, OutputPath);

        Assert.True(shortExit is 0, shortStdout + shortStderr);
        Assert.Equal(fullExit, shortExit);
        Assert.Equal(await File.ReadAllTextAsync(OutputPath, Token), shortSarif);
        Assert.Equal(fullStdout, shortStdout);
        Assert.Equal(fullStderr, shortStderr);
        Assert.Contains("nothing-affected", shortSarif, StringComparison.Ordinal);
    }

    // #1369 S4-1b, the lazy decision: on a host without bwrap (the PATH holds git alone, GitOnlyPath), a clean tree against HEAD
    // is still the nothing-affected report with exit 0 - nothing decided, probed or refused before the restore the empty change
    // set never reaches. Its control: the same PATH with one changed file reaches the restore, whose decision refuses it as
    // SYT-PREFLIGHT (exit 2), so the PATH does hide bwrap. Vacuity: the empty half passes on 3f0d7ebe1 by design (the pin of
    // the lazy order); the control half fails there (the restore ran on the host and failed SY-BUILD on the broken project).
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task AnEmptyChangeSetOnAHostWithoutBwrap_IsStillNothingAffectedWithExitZeroAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the restore sandbox and its decision are Linux only (decision 0009)");

        List<string> changedProblems = await GitOnlyPath.RunWithAsync(_temp.Combine("programs"), beforeExec: string.Empty, async () => await NothingAffectedThenOneChangeAsync());

        Assert.Equal(["SYT-PREFLIGHT"], changedProblems);
    }

    // The accepted trade-off of #1368 C3 (EmptyChangeSet), pinned: a solution that cannot be restored is exit 0,
    // nothing-affected, while the change set is empty, and exit 2 (SY-BUILD) as soon as one file changed. The unloadable part
    // is the project, or the solution file itself.
    [Theory]
    [InlineData("project")]
    [InlineData("solution")]
    public async Task AnUnloadableSolution_IsExitZeroOnAnEmptyChangeSetAndExitTwoOnOneChangedFileAsync(string unloadable)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(Repository);
        if (unloadable is "solution")
        {
            _ = _temp.WriteFile("repo/Fixture.slnx", "<Solution><Broken");
            await InProcessRun.CommitAllAsync(Repository, "unloadable solution");
        }

        List<string> changedProblems = await NothingAffectedThenOneChangeAsync();

        Assert.Equal(["SY-BUILD"], changedProblems);
    }

    // `mutate --affected` reads its change set through the same step as `check` (the preparation without the short-circuit):
    // the untracked output of an earlier run under artifacts/sy11a-test/ (mutate.json, coverage) is left out of it too. The
    // restore of the broken project then fails, and the failure carries the change set the run read.
    [Fact]
    public async Task MutateAffected_LeavesTheTestToolsOwnUntrackedOutputOutOfItsChangeSetAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(Repository);
        WriteUnderTheRepository(
            ("artifacts/sy11a-test/mutate.json", "{}"),
            ("artifacts/sy11a-test/run/Lib.Tests/coverage.cobertura.0a1b2c.xml", "<coverage />"),
            ("artifacts/sy11a-lint/check.sarif", "{}"));
        using TestRunScope run = TestRunScope.Start(Repository);

        AffectedContextResult prepared = await PrepareWithoutShortCircuitAsync(run, Solution, Repository);

        AffectedContextFailure failure = Assert.IsType<AffectedContextFailure>(prepared.Failure);
        Assert.Equal(AffectedContextFailureKind.Restore, failure.Kind);
        Assert.Equal(["artifacts/sy11a-lint/check.sarif"], failure.ChangeSet!.ChangedFiles);
    }

    // #1372: the coverage and test results of an earlier run, and its default report, are untracked files under
    // artifacts/sy11a-test/: not in sy11a.changedFiles, and the run still short-circuits.
    [Fact]
    public async Task OnlyTheTestToolsOwnUntrackedOutputChanged_IsNotAChangeAndStillShortCircuitsAsync()
    {
        WriteUnderTheRepository(
            ("artifacts/sy11a-test/run/Lib.Tests/coverage.cobertura.0a1b2c.xml", "<coverage />"),
            ("artifacts/sy11a-test/run/Lib.Tests/TestResults/results.trx", "<TestRun />"),
            ("artifacts/sy11a-test/check.sarif", "{}"));

        using JsonDocument report = await NothingAffectedReportAsync();

        Assert.Empty(ProblemIdsOf(report));
    }

    // A tracked file under artifacts/sy11a-test/ and the untracked artifacts of the other tools still count: the change set is
    // not empty, the run goes the full way and its restore of the broken project fails (SY-BUILD, exit 2) with the change set
    // in the report.
    [Fact]
    public async Task ATrackedFileThereAndOtherToolsArtifacts_StillCountAndGoTheFullWayAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(Repository);
        _ = _temp.WriteFile("repo/artifacts/sy11a-test/baseline.json", "{}");
        await InProcessRun.CommitAllAsync(Repository, "tracked artifact");
        WriteUnderTheRepository(
            ("artifacts/sy11a-test/baseline.json", "{ \"changed\": true }"),
            ("artifacts/sy11a-test/run/Lib.Tests/coverage.cobertura.0a1b2c.xml", "<coverage />"),
            ("artifacts/sy11a-lint/check.sarif", "{}"),
            ("artifacts/sy11a-arch/check.sarif", "{}"),
            ("artifacts/other.txt", "o"));

        using JsonDocument report = await CheckedReportAsync(expectedExit: 2);

        AssertSyBuildWithTheChangedFiles(report, "artifacts/other.txt", "artifacts/sy11a-arch/check.sarif", "artifacts/sy11a-lint/check.sarif", "artifacts/sy11a-test/baseline.json");
    }

    // One changed source file goes the full way: the restore runs and fails on the broken project.
    [Fact]
    public async Task AnyOneChangedFile_GoesTheFullWayAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(Repository);
        _ = _temp.WriteFile("repo/docs/readme.md", "# changed\n");

        using JsonDocument report = await CheckedReportAsync(expectedExit: 2);

        AssertSyBuildWithTheChangedFiles(report, "docs/readme.md");
    }

    // A base git cannot resolve keeps the git failure's report: SY-GIT, exit 2.
    [Fact]
    public async Task ABadBase_KeepsTheSyGitReportAsync()
    {
        using JsonDocument report = await CheckedReportAsync(expectedExit: 2, baseRef: "no-such-ref");

        AssertTheSyGitReport(report);
    }

    // The test-change analysis runs before the short-circuit (CommonSteps.PrepareAffectedContextAsync), so its failure on an empty
    // change set keeps its own report: the git on the PATH (GitOnlyPath, a stand-in for the host's git) passes the change-set
    // calls through and fails the test-change diff (`git diff -U0`, GitChanges.GetChangedLinesAndRenamesPairingMovesAsync),
    // so the run ends with the test-change arm's SY-GIT, exit 2, never the nothing-affected report. #1369 S4-1b: the earlier
    // setup (a TMPDIR link inside the repository) is now refused before git runs (CommonSteps.CreateTempRoot, #1388), hence the
    // stand-in. Vacuity: a short-circuit moved ahead of the test-change analysis turns the row into exit 0, nothing-affected.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task ATestChangeFailureOnAnEmptyChangeSet_KeepsItsFailureReportAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the stand-in git is a shell script (decision 0009)");
        const string FailTheTestChangeDiff = "for a in \"$@\"; do if [ \"$a\" = -U0 ]; then echo 'fatal: the stand-in fails the test-change diff' >&2; exit 128; fi; done\n";

        using JsonDocument report = await GitOnlyPath.RunWithAsync(_temp.Combine("programs"), FailTheTestChangeDiff, async () => await CheckedReportAsync(expectedExit: 2));

        AssertTheSyGitReport(report);
    }

    // `mutate --affected` has no short-circuit: on the same empty change set it still restores, and the broken project fails
    // the restore (the SY-BUILD stderr line, exit 2).
    [Fact]
    public async Task MutateAffected_OnAnEmptyChangeSet_StillRestoresAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(Repository);
        using TestRunScope run = TestRunScope.Start(Repository);

        (int exitCode, string stdout, string stderr) = await ConsoleCapture.RunAsync(async () => await MutateCommand.RunAffectedAsync(
            Solution, run.TempRoot, _temp.Combine("out", "mutate.json"), Repository, "HEAD", Repository, run.Sandbox, DotnetHost.Resolve(), Token));

        Assert.True(exitCode is 2, stdout + stderr);
        Assert.StartsWith("sy11a-test: SY-BUILD: " + RestoreFailedPrefix, stderr, StringComparison.Ordinal);
    }

    // `check --affected` of the fixture against `baseRef` in this process, its exit asserted to be `expectedExit`: the SARIF it
    // wrote.
    private async Task<JsonDocument> CheckedReportAsync(int expectedExit, string baseRef = "HEAD")
    {
        (int exitCode, string stdout, string stderr, string report) = await InProcessRun.CheckAsync(Solution, OutputPath, affected: true, baseRef);
        Assert.True(exitCode == expectedExit, stdout + stderr);
        return JsonDocument.Parse(report);
    }

    // `check --affected` of a tree with nothing to check: exit 0, the nothing-affected status and no changed files; the SARIF.
    private async Task<JsonDocument> NothingAffectedReportAsync()
    {
        JsonDocument report = await CheckedReportAsync(expectedExit: 0);
        JsonElement properties = PropertiesOf(report);
        Assert.Equal("nothing-affected", properties.GetProperty("sy11a.status").GetString());
        Assert.Empty(properties.GetProperty("sy11a.changedFiles").EnumerateArray());
        return report;
    }

    // The clean tree's nothing-affected report with no problem, then one changed file run the full way (exit 2): that run's
    // problem ids.
    private async Task<List<string>> NothingAffectedThenOneChangeAsync()
    {
        using (JsonDocument empty = await NothingAffectedReportAsync())
        {
            Assert.Empty(ProblemIdsOf(empty));
        }

        _ = _temp.WriteFile("repo/docs/readme.md", "# changed\n");
        using JsonDocument changed = await CheckedReportAsync(expectedExit: 2);
        return ProblemIdsOf(changed);
    }

    // A git failure's report: SY-GIT, and not the nothing-affected status.
    private static void AssertTheSyGitReport(JsonDocument report)
    {
        Assert.Equal(["SY-GIT"], ProblemIdsOf(report));
        Assert.NotEqual("nothing-affected", PropertiesOf(report).GetProperty("sy11a.status").GetString(), StringComparer.Ordinal);
    }

    // Writes each (path, content) pair under the repository.
    private void WriteUnderTheRepository(params (string Path, string Content)[] files)
    {
        foreach ((string path, string content) in files)
        {
            _ = _temp.WriteFile("repo/" + path, content);
        }
    }

    // The shared affected preparation without the short-circuit (as `mutate` asks for it) in the run scope's temp root and
    // under its sandbox decision; that arm never answers the empty change set.
    private static async Task<AffectedContextResult> PrepareWithoutShortCircuitAsync(TestRunScope run, string solution, string repository)
    {
        Assert.Null(run.Refusal);
        AffectedContextResult prepared = await CommonSteps.PrepareAffectedContextAsync(
            solution, run.TempRoot, repository, "HEAD", repository, run.Sandbox, DotnetHost.Resolve(), shortCircuitEmptyChangeSet: false, Token);
        Assert.False(prepared.IsEmptyChangeSet);
        return prepared;
    }

    // The report of a run that went the full way to the broken project's restore: one SY-BUILD problem and the change set.
    private static void AssertSyBuildWithTheChangedFiles(JsonDocument report, params string[] changedFiles)
    {
        Assert.Equal(["SY-BUILD"], ProblemIdsOf(report));
        Assert.Equal(changedFiles, PropertiesOf(report).GetProperty("sy11a.changedFiles").EnumerateArray().Select(e => e.GetString()), StringComparer.Ordinal);
    }

    // The full path of an empty change set, run for real: the shared preparation without the short-circuit (git, the
    // test-change analysis, the restore and the graph read), then check's own selection step (the private
    // ResolveSelectionForAffectedAsync), whose Nothing exit writes the report. The console is captured over both.
    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunFullPathOfAnEmptyChangeSetAsync(string solution, string repository, string output)
    {
        MethodInfo resolve = typeof(CheckCommand).GetMethod("ResolveSelectionForAffectedAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(resolve);
        using TestRunScope run = TestRunScope.Start(repository);
        return await ConsoleCapture.RunAsync(async () =>
        {
            AffectedContextResult prepared = await PrepareWithoutShortCircuitAsync(run, solution, repository);
            AffectedContext context = prepared.Context ?? throw new InvalidOperationException("the full path did not prepare a context: " + prepared.Failure?.Kind);
            Assert.Empty(context.ChangeSet.ChangedFiles);
            Task<(AffectedSelection Selection, ProjectGraph? Graph, int? EarlyExit)> selected =
                (Task<(AffectedSelection Selection, ProjectGraph? Graph, int? EarlyExit)>)resolve.Invoke(null, [context, CommonSteps.GraphDirectoryOf(run.TempRoot), output, repository])!;
            (AffectedSelection selection, _, int? earlyExit) = await selected;
            Assert.Equal(AffectedKind.Nothing, selection.Kind);
            return earlyExit ?? -1;
        });
    }

    private static JsonElement PropertiesOf(JsonDocument report)
        => report.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0].GetProperty("properties");

    private static List<string> ProblemIdsOf(JsonDocument report)
    {
        JsonElement invocation = report.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0];
        return invocation.TryGetProperty("toolExecutionNotifications", out JsonElement notifications)
            ? [.. notifications.EnumerateArray().Select(n => n.GetProperty("descriptor").GetProperty("id").GetString()!)]
            : [];
    }
}
