using System.Reflection;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Cli;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1368 C3 and #1372: <c>sy11a-lint check --affected</c> on an empty change set writes the nothing-affected report before the
/// restore and the graph read, and the untracked output of an earlier lint run (under <c>artifacts/sy11a-lint/</c>) is not a
/// change. The fixture's only project cannot be loaded (<c>&lt;Project&gt;&lt;Broken</c>), so a run that reaches the
/// restore or the graph read fails with exit 2; a run that answers nothing-affected with exit 0 has read neither. The
/// short-circuit's report is compared with the one the full path writes for a Nothing selection (the private
/// <c>WriteNothingAffectedReport</c> the graph-read branch calls), byte for byte: the same writer over the same inputs, not
/// the full path run for real. The lint has no seam that runs its full path on an empty change set (the short-circuit is
/// unconditional in the private run; past it come the trust roots, the run targets copy and the bwrap-sandboxed restore and
/// graph read, which a test would have to rebuild by hand), so the real run is pinned on the test tool's side, where the
/// shared preparation takes a switch (CheckCommandEmptyChangeSetTests). The tool runs as a child process; the
/// expected report is written in this process with the console redirected, so the class runs in the serial collection.
/// </summary>
[Collection(GateEnvironmentTests.SerialName)]
public sealed class AffectedEmptyChangeSetTests : IAsyncLifetime
{
    private const string ShortCircuitLine = "phase: short-circuit-empty-change-set ";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-lint-empty-").FullName;

    private string Repository => Path.Combine(_root, "repo");

    private string OutputPath => Path.Combine(_root, "out", "check.sarif");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _ = Directory.CreateDirectory(Repository);
        await Git.InitAsync(Repository);
        Write("Fixture.slnx", "<Solution>\n  <Project Path=\"App/App.csproj\" />\n</Solution>\n");
        Write("App/App.csproj", "<Project><Broken");
        _ = await Git.RunAsync(Repository, "add", "-A");
        _ = await Git.RunAsync(Repository, "commit", "-q", "-m", "initial");
        await Git.SetOriginHeadAsync(Repository);
    }

    public ValueTask DisposeAsync()
    {
        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }

    // A clean tree at the base: exit 0, the nothing-affected report with no changed file, and the SARIF, the Markdown on
    // stdout and the (empty) default stderr are the ones the full path writes for the same change set.
    [Fact]
    public async Task EmptyChangeSet_WritesTheFullPathsNothingAffectedReportWithoutARestoreOrAGraphReadAsync()
    {
        ToolRun run = LoadSarif(await CheckAsync(["--affected"], OutputPath), OutputPath);

        run.AssertExit(0);
        Assert.Equal("nothing-affected", Property(run.Sarif, "sy11a.status"));
        Assert.Equal("affected", Property(run.Sarif, "sy11a.mode"));
        Assert.Empty(Prop(run.Sarif, "sy11a.changedFiles")!.AsArray());
        Assert.StartsWith("sy11a-lint: nothing affected", run.Stdout, StringComparison.Ordinal);
        Assert.Equal(string.Empty, run.Stderr);

        string sarif = await File.ReadAllTextAsync(OutputPath, Token);
        File.Delete(OutputPath);
        (int expectedExit, string expectedStdout, string expectedStderr) = await WriteFullPathNothingAffectedReportAsync(OutputPath);

        Assert.Equal(expectedExit, run.ExitCode);
        Assert.Equal(await File.ReadAllTextAsync(OutputPath, Token), sarif);
        Assert.Equal(expectedStdout, run.Stdout);
        Assert.Equal(expectedStderr, run.Stderr);
    }

    // With the phase lines on, the run shows the short-circuit and no restore, sandbox or graph phase.
    [Fact]
    public async Task EmptyChangeSet_WithPhaseTimings_ShowsTheShortCircuitAndNoRestoreOrGraphPhaseAsync()
    {
        ToolRun run = await CheckAsync(["--affected"], OutputPath, PhaseTimingsOn());

        run.AssertExit(0);
        Assert.Contains(ShortCircuitLine, run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("phase: restore ", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("phase: sandbox ", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("phase: graph ", run.Stderr, StringComparison.Ordinal);
    }

    // #1372: the default report of an earlier run (artifacts/sy11a-lint/check.sarif, untracked) is the only file in the
    // working tree: the second run's change set is still empty and it still short-circuits.
    [Fact]
    public async Task OnlyTheLintsOwnUntrackedReportChanged_StillShortCircuitsAsync()
    {
        string ownReport = Path.Combine(Repository, "artifacts", "sy11a-lint", "check.sarif");
        Write("artifacts/sy11a-lint/run/selection.txt", "an earlier run's selection directory");
        ToolRun first = await CheckAsync(["--affected"], output: null);
        first.AssertExit(0);
        Assert.True(File.Exists(ownReport), first.Describe());

        ToolRun second = LoadSarif(await CheckAsync(["--affected"], output: null, PhaseTimingsOn()), ownReport);

        second.AssertExit(0);
        Assert.Equal("nothing-affected", Property(second.Sarif, "sy11a.status"));
        Assert.Empty(Prop(second.Sarif, "sy11a.changedFiles")!.AsArray());
        Assert.Contains(ShortCircuitLine, second.Stderr, StringComparison.Ordinal);
    }

    // A base git cannot resolve keeps its own error path: the SY-GIT report, exit 2, no short-circuit.
    [Fact]
    public async Task ABadBase_IsTheSyGitReportWithExitTwoAsync()
    {
        ToolRun run = LoadSarif(await CheckAsync(["--affected", "--base", "no-such-ref"], OutputPath, PhaseTimingsOn()), OutputPath);

        run.AssertExit(2);
        Assert.Equal("SY-GIT", (string?)Assert.Single(Notifications(run.Sarif))["descriptor"]!["id"]);
        Assert.DoesNotContain(ShortCircuitLine, run.Stderr, StringComparison.Ordinal);
    }

    // Any one changed file goes the full way: the graph read of the broken project fails the run (exit 2), the change set is
    // in the report, and no short-circuit line is written. Another tool's untracked artifacts and a file right under
    // artifacts/ count as changes for the lint.
    [Theory]
    [InlineData("docs/readme.md")]
    [InlineData("artifacts/sy11a-test/check.sarif")]
    [InlineData("artifacts/sy11a-arch/check.sarif")]
    [InlineData("artifacts/other.txt")]
    public async Task AnyOneChangedFile_GoesTheFullWayAsync(string path)
    {
        Write(path, "changed");

        ToolRun run = LoadSarif(await CheckAsync(["--affected"], OutputPath, PhaseTimingsOn()), OutputPath);

        run.AssertExit(2);
        Assert.NotEqual("nothing-affected", Property(run.Sarif, "sy11a.status"), StringComparer.Ordinal);
        Assert.Equal([path], Prop(run.Sarif, "sy11a.changedFiles")!.AsArray().Select(n => (string?)n), StringComparer.Ordinal);
        Assert.DoesNotContain(ShortCircuitLine, run.Stderr, StringComparison.Ordinal);
        Assert.Contains(Notifications(run.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-GRAPH" or "SY-SANDBOX");
    }

    // A tracked file under the lint's own artifacts root is the repository's own: a change to it goes the full way.
    [Fact]
    public async Task ATrackedFileUnderTheLintsOwnArtifactsRoot_GoesTheFullWayAsync()
    {
        Write("artifacts/sy11a-lint/baseline.json", "{}");
        _ = await Git.RunAsync(Repository, "add", "-A");
        _ = await Git.RunAsync(Repository, "commit", "-q", "-m", "tracked artifact");
        await Git.SetOriginHeadAsync(Repository);
        Write("artifacts/sy11a-lint/baseline.json", "{ \"changed\": true }");

        ToolRun run = LoadSarif(await CheckAsync(["--affected"], OutputPath, PhaseTimingsOn()), OutputPath);

        run.AssertExit(2);
        Assert.Equal(["artifacts/sy11a-lint/baseline.json"], Prop(run.Sarif, "sy11a.changedFiles")!.AsArray().Select(n => (string?)n), StringComparer.Ordinal);
        Assert.DoesNotContain(ShortCircuitLine, run.Stderr, StringComparison.Ordinal);
    }

    // The accepted trade-off of #1368 C3 (EmptyChangeSet), pinned: a solution the graph read cannot load is exit 0,
    // nothing-affected, while the change set is empty (the read does not run), and exit 2 (SY-GRAPH, or SY-SANDBOX on a host
    // without a usable bwrap) as soon as one file changed. The unloadable part is the project, or the solution file itself.
    [Theory]
    [InlineData("project")]
    [InlineData("solution")]
    public async Task AnUnloadableSolution_IsExitZeroOnAnEmptyChangeSetAndExitTwoOnOneChangedFileAsync(string unloadable)
    {
        if (unloadable is "solution")
        {
            Write("Fixture.slnx", "<Solution><Broken");
            _ = await Git.RunAsync(Repository, "add", "-A");
            _ = await Git.RunAsync(Repository, "commit", "-q", "-m", "unloadable solution");
            await Git.SetOriginHeadAsync(Repository);
        }

        ToolRun empty = LoadSarif(await CheckAsync(["--affected"], OutputPath), OutputPath);
        empty.AssertExit(0);
        Assert.Equal("nothing-affected", Property(empty.Sarif, "sy11a.status"));

        Write("docs/readme.md", "# changed\n");
        File.Delete(OutputPath);
        ToolRun changed = LoadSarif(await CheckAsync(["--affected"], OutputPath), OutputPath);

        changed.AssertExit(2);
        Assert.Contains(Notifications(changed.Sarif), n => (string?)n["descriptor"]!["id"] is "SY-GRAPH" or "SY-SANDBOX");
    }

    private static Dictionary<string, string> PhaseTimingsOn() => new(StringComparer.Ordinal) { ["SY11A_PHASE_TIMINGS"] = "1" };

    // The lint run on the fixture repository from its root; a run that crashed fails here, not on a later assertion.
    private async Task<ToolRun> CheckAsync(IReadOnlyList<string> arguments, string? output, IReadOnlyDictionary<string, string>? environment = null)
    {
        string[] outputArguments = output is null ? [] : ["--output", output];
        ToolRun run = await RunAsync(["check", .. arguments, Repository, .. outputArguments], environment, workingDirectory: Repository);
        Assert.DoesNotContain("internal error", run.Stderr, StringComparison.Ordinal);
        return run;
    }

    // The report the full path writes when the graph read answers Nothing (CheckCommand.RunAffectedAsync, the Nothing
    // branch): WriteNothingAffectedReport over the same mutation summary and the same change set, with the console
    // redirected.
    private async Task<(int ExitCode, string Stdout, string Stderr)> WriteFullPathNothingAffectedReportAsync(string outputPath)
    {
        string mutationSummaryMarkdown = await MutateSummaryWriter.RenderAsync(Repository, Token);
        ChangeSet changeSet = await GitChanges.GetAsync(Repository, baseRef: null, LintReportFile.ToolName, Token);
        MethodInfo write = typeof(CheckCommand).GetMethod("WriteNothingAffectedReport", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(write);
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        await using StringWriter stdout = new();
        await using StringWriter stderr = new();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            int exitCode = (int)write.Invoke(null, [mutationSummaryMarkdown, changeSet, outputPath, Repository])!;
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private void Write(string relativePath, string content)
    {
        string full = Path.Combine(Repository, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }
}
