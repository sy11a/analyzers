namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// <c>sy11a-lint check</c> verifies the two MSBuild targets files next to the assembly against the SHA-256 the build embedded
/// (decision 0009, #472): a changed or missing file ends the run with exit 2 and SY-TRUST on stderr before any build. The tool
/// runs from a copy of its own files, so the shared test output stays as the build wrote it.
/// </summary>
public sealed class ToolTargetsEndToEndTests : IDisposable
{
    private const string LintTargets = "sy11a-lint.targets";
    private const string InjectTargets = "sy11a.inject.targets";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-lint-targets-e2e-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string CopyOfTheTool() => ToolHarness.CopyTool(Path.Combine(_root, "tool"));

    // The empty directory the check runs on (and in).
    private string TargetDirectory() => Directory.CreateDirectory(Path.Combine(_root, "target")).FullName;

    private string SarifPath => Path.Combine(_root, "out", "check.sarif");

    [Theory]
    [InlineData(LintTargets)]
    [InlineData(InjectTargets)]
    public async Task TargetsFileWithOtherBytes_IsExitTwoWithSyTrustOnStderrAsync(string name)
    {
        string tool = CopyOfTheTool();
        await File.AppendAllTextAsync(Path.Combine(tool, name), "<!-- tampered -->\n", TestContext.Current.CancellationToken);

        string target = TargetDirectory();

        ToolRun run = await ToolHarness.RunAsync(["check", "--full", target, "--output", SarifPath], toolDirectory: tool, workingDirectory: target);

        run.AssertExit(2);
        Assert.Contains($"SY-TRUST: {name} at {Path.Combine(tool, name)} does not match the hash sy11a-lint was built with", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("sy11a-lint: could not check", run.Stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "out", "check.sarif")), "no SARIF may be written when the tool refused to run.");
    }

    [Fact]
    public async Task TargetsFileReplacedByAnEmptyFile_IsExitTwoWithSyTrustAsync()
    {
        string tool = CopyOfTheTool();
        await File.WriteAllTextAsync(Path.Combine(tool, LintTargets), string.Empty, TestContext.Current.CancellationToken);

        string target = TargetDirectory();

        ToolRun run = await ToolHarness.RunAsync(["check", "--full", target, "--output", SarifPath], toolDirectory: tool, workingDirectory: target);

        run.AssertExit(2);
        Assert.Contains("SY-TRUST: " + LintTargets, run.Stderr, StringComparison.Ordinal);
    }

    // Before #472 a missing file was "targets file not found next to assembly"; it is now the missing-file SY-TRUST.
    [Fact]
    public async Task MissingLintTargetsFile_IsExitTwoWithSyTrustAsync()
    {
        string tool = CopyOfTheTool();
        File.Delete(Path.Combine(tool, LintTargets));

        string target = TargetDirectory();

        ToolRun run = await ToolHarness.RunAsync(["check", "--full", target, "--output", SarifPath], toolDirectory: tool, workingDirectory: target);

        run.AssertExit(2);
        Assert.Contains($"SY-TRUST: {LintTargets} at {Path.Combine(tool, LintTargets)} is missing", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("sy11a-lint: could not check", run.Stderr, StringComparison.Ordinal);
    }

    // The inject targets file is checked when it is there; a tool without one (a package that does not ship it) is not refused for it.
    [Fact]
    public async Task MissingInjectTargetsFile_IsNotRefusedByTheHashCheckAsync()
    {
        string tool = CopyOfTheTool();
        File.Delete(Path.Combine(tool, InjectTargets));

        string target = TargetDirectory();

        ToolRun run = await ToolHarness.RunAsync(["check", "--full", target, "--output", SarifPath], toolDirectory: tool, workingDirectory: target);

        Assert.DoesNotContain("SY-TRUST: " + InjectTargets, run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("does not match the hash sy11a-lint was built with", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UntamperedTool_IsNotRefusedByTheHashCheckAsync()
    {
        string tool = CopyOfTheTool();

        string target = TargetDirectory();

        ToolRun run = await ToolHarness.RunAsync(["check", "--full", target, "--output", SarifPath], toolDirectory: tool, workingDirectory: target);

        Assert.DoesNotContain("does not match the hash sy11a-lint was built with", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("sy11a-lint: could not check", run.Stderr, StringComparison.Ordinal);
    }
}
