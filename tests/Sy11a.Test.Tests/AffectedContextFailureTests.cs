using System.Reflection;
using System.Text.Json;
using Sy11a.Cli.SmallTests;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// `CheckCommand.MapAffectedFailureToReport` is private, and the shared step that produces the failures
// (`CommonSteps.PrepareAffectedContextAsync`) needs real git and dotnet processes. So the failures are built
// by hand, through the typed factories `PrepareAffectedContextAsync` uses, and handed to the private mapping
// by reflection. That mapping is the one place `check` turns a failure into its SARIF report.
[Collection(ConsoleCollection.Name)]
public sealed class AffectedContextFailureTests : IDisposable
{
    // The text of a graph read the build sandbox refused (TestSandboxStep.RefusalPrefix of "graph read", then the refusal).
    private const string GraphReadRefusal = "the build sandbox cannot run the graph read: X";

    private static readonly ChangeSet _changeSet = new("origin/master", "abc123", ["src/Lib/A.cs"]);

    // An R-073 note of the run (TestChangeAnalysis.ToFindings): a removed test.
    private static readonly Finding _deletedNote = new("SYT-DELETED", "note", "test Lib.Tests.ATests.Gone was removed (R-073)", "tests/Lib.Tests/ATests.cs", 3, 1, 3, 1, [], []);

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    // The private mapping of `check` for `failure`, as the writer of one report to a given SARIF path (WriteReportAsync).
    private Func<string, int> MappingOf(AffectedContextFailure failure)
    {
        MethodInfo method = typeof(CheckCommand).GetMethod(
            "MapAffectedFailureToReport",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(method);
        return path => (int)method.Invoke(null, [failure, path, _temp.Path])!;
    }

    // One report `write` writes to the row's SARIF path, with Console.Out captured: its exit code, the stdout and the path.
    private async Task<(int ExitCode, string Stdout, string SarifPath)> WriteReportAsync(Func<string, int> write)
    {
        string sarifPath = _temp.Combine("out", "check.sarif");
        (int exitCode, string stdout, _) = await ConsoleCapture.RunAsync(() => Task.FromResult(write(sarifPath)));
        return (exitCode, stdout, sarifPath);
    }

    private static async Task<(int ExitCode, string Stderr)> MapToStderrAsync(AffectedContextFailure failure)
    {
        TextWriter original = Console.Error;
        await using StringWriter captured = new();
        Console.SetError(captured);
        try
        {
            int exitCode = await failure.WriteStderrLineAndExitAsync();
            return (exitCode, captured.ToString());
        }
        finally
        {
            Console.SetError(original);
        }
    }

    // The invocation properties of the SARIF at `sarifPath`.
    private static async Task<JsonElement> PropertiesAtAsync(string sarifPath)
    {
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(sarifPath, TestContext.Current.CancellationToken));
        return document.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0].GetProperty("properties").Clone();
    }

    // The SARIF at `sarifPath` is of `mode` and holds no change set: no base, no changed files.
    private static async Task AssertModeWithoutAChangeSetAsync(string sarifPath, string mode)
    {
        JsonElement properties = await PropertiesAtAsync(sarifPath);
        Assert.Equal(mode, properties.GetProperty("sy11a.mode").GetString());
        Assert.False(properties.TryGetProperty("sy11a.base", out _));
        Assert.False(properties.TryGetProperty("sy11a.changedFiles", out _));
    }

    private static List<string> RuleIdsOf(string sarifPath)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(sarifPath));
        return [.. document.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray().Select(r => r.GetProperty("ruleId").GetString()!)];
    }

    private static (string Id, string Message) ToolProblemOf(string sarifPath)
    {
        (string id, string message, _) = SarifToolProblem.Of(sarifPath);
        return (id, message);
    }

    // `check`'s report of `failure`: exit 2, the one tool problem `id` with `message`, and the SARIF path on stdout; the path.
    private async Task<string> AssertCheckReportAsync(AffectedContextFailure failure, string id, string message)
    {
        (int exitCode, string stdout, string sarifPath) = await WriteReportAsync(MappingOf(failure));
        Assert.Equal(2, exitCode);
        Assert.Equal((id, message), ToolProblemOf(sarifPath));
        Assert.Contains($"sarif: {sarifPath}", stdout, StringComparison.Ordinal);
        return sarifPath;
    }

    [Fact]
    public async Task Check_GitFailure_WritesTheSarifWithSyGitAsync()
    {
        _ = await AssertCheckReportAsync(
            AffectedContextFailure.Git(new AffectedException("git diff failed")), "SY-GIT", "git diff failed");
    }

    [Fact]
    public async Task Check_TestChangeFailure_WritesTheSarifWithSyGitAsync()
    {
        _ = await AssertCheckReportAsync(
            AffectedContextFailure.TestChanges(new AffectedException("test-change diff failed"), _changeSet), "SY-GIT", "test-change diff failed");
    }

    // #1388: a git read the sandbox refused (the diff's temp root under the repository) is SY-SANDBOX, in the SARIF of
    // `check` and on the stderr line of `mutate`, for both git failure kinds.
    [Theory]
    [InlineData("git")]
    [InlineData("test-changes")]
    public async Task ASandboxRefusedGitRead_IsSySandboxInTheSarifAndOnStderrAsync(string kind)
    {
        AffectedException exception = new("the temp root is refused", AffectedException.SandboxRuleId);
        AffectedContextFailure failure = kind is "git"
            ? AffectedContextFailure.Git(exception)
            : AffectedContextFailure.TestChanges(exception, _changeSet);

        (int checkExit, _, string sarifPath) = await WriteReportAsync(MappingOf(failure));
        (int mutateExit, string stderr) = await MapToStderrAsync(failure);

        Assert.Equal((2, 2), (checkExit, mutateExit));
        Assert.Equal(("SY-SANDBOX", "the temp root is refused"), ToolProblemOf(sarifPath));
        Assert.Equal($"sy11a-test: SY-SANDBOX: the temp root is refused{Environment.NewLine}", stderr);
    }

    [Fact]
    public async Task Check_RestoreFailure_WritesTheSarifWithSyBuildAndTheOutputTailAsync()
    {
        (int exitCode, string stdout, string sarifPath) = await WriteReportAsync(MappingOf(
            AffectedContextFailure.Restore(new BuildResult(1, "NU1101: no package"), _changeSet, [])));

        Assert.Equal(2, exitCode);
        (string id, string message) = ToolProblemOf(sarifPath);
        Assert.Equal("SY-BUILD", id);
        Assert.StartsWith("the restore failed (exit 1)", message, StringComparison.Ordinal);
        Assert.Contains("NU1101: no package", message, StringComparison.Ordinal);
        Assert.Contains($"sarif: {sarifPath}", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_GraphFailure_WritesTheSarifWithSyGraphAsync()
    {
        _ = await AssertCheckReportAsync(
            AffectedContextFailure.Graph(new AffectedException("the project graph is broken"), _changeSet), "SY-GRAPH", "the project graph is broken");
    }

    [Fact]
    public async Task Check_PreflightFailures_ExitTwoWithoutAReportAsync()
    {
        (int targetsExit, string targetsStdout, string targetsSarif) = await WriteReportAsync(MappingOf(AffectedContextFailure.TargetsFile()));

        Assert.Equal(2, targetsExit);
        Assert.Empty(targetsStdout);
        Assert.False(File.Exists(targetsSarif));
    }

    [Fact]
    public async Task Check_GraphResolveFailure_WritesTheSarifWithSyGraphAndNoChangeSetAsync()
    {
        string sarifPath = await AssertCheckReportAsync(
            AffectedContextFailure.GraphResolve(new AffectedException("no project or solution file")), "SY-GRAPH", "no project or solution file");

        await AssertModeWithoutAChangeSetAsync(sarifPath, "affected");
    }

    [Theory]
    [InlineData("git", "SY-GIT")]
    [InlineData("test-changes", "SY-GIT")]
    [InlineData("graph", "SY-GRAPH")]
    [InlineData("graph-resolve", "SY-GRAPH")]
    public async Task Mutate_PipelineFailures_WriteALabelledStderrLineAndExitTwoAsync(string kind, string label)
    {
        AffectedException exception = new("it broke");
        AffectedContextFailure failure = kind switch
        {
            "git" => AffectedContextFailure.Git(exception),
            "test-changes" => AffectedContextFailure.TestChanges(exception, _changeSet),
            "graph-resolve" => AffectedContextFailure.GraphResolve(exception),
            _ => AffectedContextFailure.Graph(exception, _changeSet),
        };

        (int exitCode, string stderr) = await MapToStderrAsync(failure);

        Assert.Equal(2, exitCode);
        Assert.Equal($"sy11a-test: {label}: it broke{Environment.NewLine}", stderr);
    }

    [Fact]
    public async Task Mutate_RestoreFailure_WritesSyBuildWithTheOutputTailAsync()
    {
        (int exitCode, string stderr) = await MapToStderrAsync(
            AffectedContextFailure.Restore(new BuildResult(7, "line one"), _changeSet, []));

        Assert.Equal(2, exitCode);
        Assert.StartsWith("sy11a-test: SY-BUILD: the restore failed (exit 7). Output tail:", stderr, StringComparison.Ordinal);
        Assert.Contains("line one", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mutate_PreflightFailures_ExitTwoWithoutOutputAsync()
    {
        (int targetsExit, string targetsStderr) = await MapToStderrAsync(AffectedContextFailure.TargetsFile());

        Assert.Equal(2, targetsExit);
        Assert.Empty(targetsStderr);
    }

    // #1369 S4-1b: the restore sandbox's refusal (TestRestoreOutcome.Refused, the raw text prefixed with
    // ToolRestoreRun.RefusalPrefix) is the `Sandbox` kind: `mutate` writes exactly one SYT-PREFLIGHT line, exit 2. Vacuity: on
    // 3f0d7ebe1 neither the kind nor TestRestoreOutcome exists (the class does not compile); a refusal mapped to the restore's
    // SY-BUILD line fails the exact text.
    [Fact]
    public async Task Mutate_ASandboxRefusedRestore_WritesExactlyTheSytPreflightLineAndExitsTwoAsync()
    {
        AffectedContextFailure failure = AffectedContextFailure.OfRestore(TestRestoreOutcome.Refused("X"), _changeSet, [_deletedNote]);

        (int exitCode, string stderr) = await MapToStderrAsync(failure);

        Assert.Equal(AffectedContextFailureKind.Sandbox, failure.Kind);
        Assert.Equal(2, exitCode);
        Assert.Equal($"sy11a-test: SYT-PREFLIGHT: the restore sandbox cannot run the restore: X{Environment.NewLine}", stderr);
    }

    // #1369 S4-1b: `check` maps the same refusal to a SARIF with one SYT-PREFLIGHT problem (the prefixed text) and no SY-BUILD,
    // and keeps the run's change set (base, changed files) and its R-073 findings (the SYT-DELETED note): exit 2. Vacuity: on
    // 3f0d7ebe1 the kind does not exist (the class does not compile); a mapping through the restore's report fails on the
    // SY-BUILD id, and one through the graph-resolve report on the missing change set.
    [Fact]
    public async Task Check_ASandboxRefusedRestore_IsOneSytPreflightProblemWithTheChangeSetAndTheR073FindingsAsync()
    {
        AffectedContextFailure failure = AffectedContextFailure.OfRestore(TestRestoreOutcome.Refused("X"), _changeSet, [_deletedNote]);

        string sarifPath = await AssertCheckReportAsync(failure, "SYT-PREFLIGHT", "the restore sandbox cannot run the restore: X");

        JsonElement properties = await PropertiesAtAsync(sarifPath);
        Assert.Equal("affected", properties.GetProperty("sy11a.mode").GetString());
        Assert.Equal("origin/master", properties.GetProperty("sy11a.base").GetProperty("ref").GetString());
        Assert.Equal(["src/Lib/A.cs"], properties.GetProperty("sy11a.changedFiles").EnumerateArray().Select(e => e.GetString()), StringComparer.Ordinal);
        Assert.Equal(["SYT-DELETED"], RuleIdsOf(sarifPath), StringComparer.Ordinal);
    }

    // #1369 S4-1b: in full mode (CheckReportWriter.ReportRestoreFailure, as `check --full` reports the restore) the refusal is
    // the same one SYT-PREFLIGHT problem, exit 2, with no change set; a restore that ran and failed stays SY-BUILD "the restore
    // failed". Vacuity: on 3f0d7ebe1 ReportRestoreFailure and TestRestoreOutcome do not exist (the class does not compile).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Check_InFullMode_ARefusalIsSytPreflightAndAFailedRestoreSyBuild_WithNoChangeSetAsync(bool refused)
    {
        TestRestoreOutcome outcome = refused ? TestRestoreOutcome.Refused("X") : new TestRestoreOutcome(new BuildResult(1, "NU1101: no package"), SandboxRefusal: null);

        (int exitCode, _, string sarifPath) = await WriteReportAsync(
            path => CheckReportWriter.ReportRestoreFailure(outcome, "full", changeSet: null, findings: [], path, _temp.Path));

        Assert.Equal(2, exitCode);
        (string id, string message) = ToolProblemOf(sarifPath);
        Assert.Equal(refused ? "SYT-PREFLIGHT" : "SY-BUILD", id);
        Assert.StartsWith(refused ? "the restore sandbox cannot run the restore: X" : "the restore failed (exit 1)", message, StringComparison.Ordinal);
        await AssertModeWithoutAChangeSetAsync(sarifPath, "full");
    }

    // #1369 S4-1b: a restore that ran and failed keeps the `Restore` kind (SY-BUILD) with its result, the change set and the
    // findings; only a refusal is `Sandbox`. Vacuity: on 3f0d7ebe1 OfRestore does not exist (the class does not compile).
    [Fact]
    public void OfRestore_AFailedRestoreIsTheRestoreKind()
    {
        BuildResult failed = new(7, "line one");

        AffectedContextFailure failure = AffectedContextFailure.OfRestore(new TestRestoreOutcome(failed, SandboxRefusal: null), _changeSet, [_deletedNote]);

        Assert.Equal(AffectedContextFailureKind.Restore, failure.Kind);
        Assert.Same(failed, failure.RestoreResult);
        Assert.Same(_changeSet, failure.ChangeSet);
        Assert.Null(failure.SandboxRefusal);
        _ = Assert.Single(failure.TestChangeFindings!);
    }

    // #1369 S4-2b row 11: the graph read the build sandbox refused (TestGraphRead: an AffectedException under SYT-PREFLIGHT,
    // the step's prefix before the refusal) is SYT-PREFLIGHT in both reports that carry a graph failure - `check --full`'s
    // (CheckReportWriter.WriteGraphFailureReport, no change set) and `check --affected`'s (the Graph kind, with the change
    // set) - one problem, exit 2, never SY-GRAPH. Vacuity: on 9033bcc4f the report hard-coded SY-GRAPH for every graph failure.
    [Theory]
    [InlineData("full")]
    [InlineData("affected")]
    public async Task Check_AGraphReadTheBuildSandboxRefused_IsOneSytPreflightProblemAndNoSyGraphAsync(string mode)
    {
        AffectedException refused = new(GraphReadRefusal, "SYT-PREFLIGHT");
        Func<string, int> write = mode is "full"
            ? path => CheckReportWriter.WriteGraphFailureReport(refused, "full", changeSet: null, path, _temp.Path)
            : MappingOf(AffectedContextFailure.Graph(refused, _changeSet));

        (int exitCode, _, string sarifPath) = await WriteReportAsync(write);

        Assert.Equal(2, exitCode);
        Assert.Equal(("SYT-PREFLIGHT", GraphReadRefusal), ToolProblemOf(sarifPath));
        if (mode is "full")
        {
            await AssertModeWithoutAChangeSetAsync(sarifPath, "full");
            return;
        }

        JsonElement properties = await PropertiesAtAsync(sarifPath);
        Assert.Equal(["src/Lib/A.cs"], properties.GetProperty("sy11a.changedFiles").EnumerateArray().Select(e => e.GetString()), StringComparer.Ordinal);
    }

    // #1369 S4-2b row 11: `mutate`'s line for the same refusal is exactly
    // `sy11a-test: SYT-PREFLIGHT: the build sandbox cannot run the graph read: X`, exit 2. Vacuity: on 9033bcc4f the Graph kind
    // wrote `sy11a-test: SY-GRAPH: ...` whatever the failure's id.
    [Fact]
    public async Task Mutate_AGraphReadTheBuildSandboxRefused_WritesExactlyTheSytPreflightLineAsync()
    {
        AffectedContextFailure failure = AffectedContextFailure.Graph(new AffectedException(GraphReadRefusal, "SYT-PREFLIGHT"), _changeSet);

        (int exitCode, string stderr) = await MapToStderrAsync(failure);

        Assert.Equal(2, exitCode);
        Assert.Equal($"sy11a-test: SYT-PREFLIGHT: {GraphReadRefusal}{Environment.NewLine}", stderr);
    }

    [Fact]
    public void AffectedContextResult_CarriesOneArm()
    {
        AffectedContextFailure failure = AffectedContextFailure.TargetsFile();

        AffectedContextResult result = AffectedContextResult.Fail(failure);

        Assert.Same(failure, result.Failure);
        Assert.Null(result.Context);
    }
}
