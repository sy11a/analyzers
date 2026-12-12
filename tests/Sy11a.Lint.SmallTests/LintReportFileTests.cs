using Sy11a.Gate;
using Sy11a.Lint.Cli;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The report file of <c>sy11a-lint check</c> goes through the shared link-safe write (#794): the default report directories are made by
/// the write and not by the path resolution, a link inside the tree on the report path is refused (SY-WORKSPACE, <c>sarif: none (...)</c>)
/// for the default path and an explicit relative output alike, an explicit output wholly outside the tree is written, the mutation summary
/// prints after the report on a refusal as on a clean run, and the refusal's exit code 2, not the report's own, is what the caller gets.
/// </summary>
[Collection(LintReportFileTests.ConsoleName)]
public sealed class LintReportFileTests
{
    public const string ConsoleName = "LintReportFileConsole";

    private const string Summary = "## Mutation summary\n\nsummary text\n";

    private static CheckReport Report(CheckStatus status)
        => new(status, CheckExitCodes.For(status), [], [], Problems: [], SourceLogs: []);

    private static (int ExitCode, string Output, string Error) Write(CheckStatus status, string outputPath, string root)
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        using StringWriter stdout = new();
        using StringWriter stderr = new();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            int exitCode = LintReportFile.WriteAndReport(Summary, Report(status), outputPath, root);
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [Fact]
    public void ResolveOutputPath_CreatesNothing()
    {
        using TempDirectory root = new();

        string path = LintReportFile.ResolveOutputPath(output: null, root.Path);

        Assert.Equal(root.Combine("artifacts", "sy11a-lint", "check.sarif"), path);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
    }

    [Fact]
    public void ResolveOutputPath_TakesARelativeOutputFromTheRootAndKeepsAnAbsoluteOne()
    {
        using TempDirectory root = new();
        string absolute = root.Combine("elsewhere", "r.sarif");

        Assert.Equal(root.Combine("out", "r.sarif"), LintReportFile.ResolveOutputPath(Path.Combine("out", "r.sarif"), root.Path));
        Assert.Equal(absolute, LintReportFile.ResolveOutputPath(absolute, root.Path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
    }

    [Theory]
    [InlineData(CheckStatus.Clean, 0)]
    [InlineData(CheckStatus.Error, 2)]
    public void WriteAndReport_AFreshCloneGetsTheDefaultDirectoriesAndTheSummaryBeforeTheSarifLine(CheckStatus status, int expected)
    {
        using TempDirectory root = new();
        string path = LintReportFile.ResolveOutputPath(output: null, root.Path);

        (int exitCode, string output, string error) = Write(status, path, root.Path);

        Assert.Equal(expected, exitCode);
        Assert.True(File.Exists(path));
        Assert.Contains("sy11a-lint", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal("sarif: " + path, ReportRefusal.LastLine(output));
        string[] lines = output.TrimEnd().Split('\n', StringSplitOptions.TrimEntries);
        Assert.Equal("summary text", lines[^2]);
        Assert.Empty(error);
    }

    [Theory]
    [InlineData(CheckStatus.Clean)]
    [InlineData(CheckStatus.Findings)]
    public void WriteAndReport_ALinkAtArtifactsInsideTheTreeIsRefusedAndTheCallerGetsTwoNotTheReportsExitCode(CheckStatus status)
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts -> {O}");
        string root = lab.Resolve("{R}");
        string path = LintReportFile.ResolveOutputPath(output: null, root);

        (int exitCode, string output, string error) = Write(status, path, root);

        ReportRefusal.AssertLinkRefused(lab, "sy11a-lint", exitCode, output, error);
        string[] lines = output.TrimEnd().Split('\n', StringSplitOptions.TrimEntries);
        Assert.Equal("summary text", lines[^2]);
    }

    [Fact]
    public void WriteAndReport_ALinkAtTheToolDirectoryInsideTheTreeIsRefused()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts/sy11a-lint -> {O}");
        string root = lab.Resolve("{R}");
        string path = LintReportFile.ResolveOutputPath(output: null, root);

        (int exitCode, string output, string error) = Write(CheckStatus.Clean, path, root);

        ReportRefusal.AssertLinkRefused(lab, "sy11a-lint", exitCode, output, error);
    }

    [Fact]
    public void WriteAndReport_AnExplicitRelativeOutputThroughALinkInsideTheTreeIsRefused()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/reports -> {O}");
        string root = lab.Resolve("{R}");
        string path = LintReportFile.ResolveOutputPath(Path.Combine("reports", "r.sarif"), root);

        (int exitCode, string output, string error) = Write(CheckStatus.Clean, path, root);

        ReportRefusal.AssertLinkRefused(lab, "sy11a-lint", exitCode, output, error);
    }

    [Fact]
    public void WriteAndReport_AnExplicitAbsoluteOutputWhollyOutsideTheTreeIsWritten()
    {
        using TempDirectory root = new();
        using TempDirectory outside = new();
        string path = LintReportFile.ResolveOutputPath(outside.Combine("out", "r.sarif"), root.Path);

        (int exitCode, string output, _) = Write(CheckStatus.Clean, path, root.Path);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(path));
        Assert.Equal("sarif: " + path, ReportRefusal.LastLine(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
    }
}
