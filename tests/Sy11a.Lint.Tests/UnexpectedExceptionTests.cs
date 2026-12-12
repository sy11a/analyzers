namespace Sy11a.Lint.Tests;

public sealed class UnexpectedExceptionTests
{
    [Fact]
    public void ReportUnexpected_ReturnsTwo()
    {
        using StringWriter error = new();

        int exitCode = Program.ReportUnexpected(new InvalidOperationException("boom"), error);

        Assert.Equal(2, exitCode);
    }

    [Fact]
    public void ReportUnexpected_FirstLineNamesTypeAndMessage()
    {
        using StringWriter error = new();

        _ = Program.ReportUnexpected(new InvalidOperationException("boom"), error);

        string firstLine = error.ToString().Split('\n')[0].TrimEnd('\r');
        Assert.Equal("sy11a-lint: internal error: System.InvalidOperationException: boom", firstLine);
    }

    [Fact]
    public void ReportUnexpected_WritesFullExceptionText()
    {
        using StringWriter error = new();
        InvalidOperationException exception = new("boom", new IOException("inner"));

        _ = Program.ReportUnexpected(exception, error);

        Assert.Contains(exception.ToString(), error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ReportUnexpected_NullException_WritesBareLineAndReturnsTwo()
    {
        using StringWriter error = new();

        int exitCode = Program.ReportUnexpected(exception: null, error);

        Assert.Equal(2, exitCode);
        Assert.Equal("sy11a-lint: internal error" + Environment.NewLine, error.ToString());
    }

    // #794: the report goes through the link-safe shared write, so an output whose parent is a regular file is a refusal of
    // the workspace (SY-WORKSPACE, exit 2), not a crash of the tool.
    [Fact]
    public async Task Check_OutputUnderARegularFile_IsAWorkspaceRefusalNotAnInternalErrorAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "sy11a-lint-unexpected-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(root);
        try
        {
            string blocker = Path.Combine(root, "blocker");
            await File.WriteAllTextAsync(blocker, "not a directory", TestContext.Current.CancellationToken);
            string output = Path.Combine(blocker, "check.sarif");

            ToolRun run = await ToolHarness.RunAsync(["check", root, "--output", output]);

            run.AssertExit(2);
            Assert.StartsWith("sy11a-lint: SY-WORKSPACE:", run.Stderr, StringComparison.Ordinal);
            Assert.DoesNotContain("internal error", run.Stderr, StringComparison.Ordinal);
            Assert.False(File.Exists(output));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // A failure the gate does not guard still ends as `internal error: <Type>:` with exit 2 through the real entry point:
    // TMPDIR names a regular file, so the run's own temp root cannot be created (CheckCommand.CreateTempRoot), and the
    // DirectoryNotFoundException reaches the top-level handler of Program.
    [Fact]
    public async Task Check_UnguardedTempRootFailure_ExitsTwoWithInternalErrorAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "sy11a-lint-unexpected-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(root);
        try
        {
            string blocker = Path.Combine(root, "tmp-is-a-file");
            await File.WriteAllTextAsync(blocker, "not a directory", TestContext.Current.CancellationToken);
            Dictionary<string, string> environment = new(StringComparer.Ordinal) { ["TMPDIR"] = blocker };

            ToolRun run = await ToolHarness.RunAsync(["check", root, "--output", Path.Combine(root, "out", "check.sarif")], environment);

            run.AssertExit(2);
            Assert.StartsWith("sy11a-lint: internal error: System.IO.DirectoryNotFoundException:", run.Stderr, StringComparison.Ordinal);
            Assert.Contains("Sy11a.Lint.Cli.CheckCommand.CreateTempRoot", run.Stderr, StringComparison.Ordinal);
            Assert.DoesNotContain("SY-WORKSPACE", run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
