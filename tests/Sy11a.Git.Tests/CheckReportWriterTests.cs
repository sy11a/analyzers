using Sy11a.Gate;
using Sy11a.Git.Cli;

namespace Sy11a.Git.Tests;

/// <summary>
/// The report writer of the check: the SARIF file at the path, the exit code of the report's status and the console lines.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class CheckReportWriterTests
{
    private static CheckReport ReportOf(CheckStatus status, params Finding[] findings)
    {
        RuleInfo[] rules = findings.Length is 0
            ? []
            : [new RuleInfo("SYG9999", "A rule", FullDescription: null, HelpUri: null, Why: null, Do: null, Not: null)];
        return new CheckReport(status, CheckExitCodes.For(status), rules, findings, Problems: [], SourceLogs: []);
    }

    private static (int ExitCode, string Output, string Path) Write(CheckReport report, string repositoryRoot, string path)
    {
        TextWriter previous = Console.Out;
        using StringWriter output = new();
        try
        {
            Console.SetOut(output);
            int exitCode = CheckReportWriter.Writer.WriteAndReport(report, path, repositoryRoot);
            return (exitCode, output.ToString(), path);
        }
        finally
        {
            Console.SetOut(previous);
        }
    }

    [Theory]
    [InlineData(CheckStatus.Clean, 0)]
    [InlineData(CheckStatus.NothingAffected, 0)]
    [InlineData(CheckStatus.Findings, 1)]
    [InlineData(CheckStatus.Error, 2)]
    public void WriteAndReport_returns_the_exit_code_of_the_report_and_writes_the_sarif_and_the_console_lines(CheckStatus status, int expected)
    {
        string root = Path.Combine(Path.GetTempPath(), "sy11a-git-test-writer-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(root, "nested", "dir", "check.sarif");
            Finding[] findings = status is CheckStatus.Findings
                ? [new Finding("SYG9999", "error", "a finding", "src/a.txt", StartLine: 1, StartColumn: 1, EndLine: 1, EndColumn: 2, Projects: [], TargetFrameworks: [])]
                : [];

            (int exitCode, string output, string _) = Write(ReportOf(status, findings), root, path);

            Assert.Equal(expected, exitCode);
            Assert.True(File.Exists(path));
            SarifFile sarif = SarifFile.Read(path);
            Assert.Equal("sy11a-git", sarif.ToolName);
            Assert.Equal(findings.Length, sarif.ResultCount);
            Assert.Contains("sy11a-git", output, StringComparison.Ordinal);
            Assert.EndsWith("sarif: " + path + Environment.NewLine, output, StringComparison.Ordinal);
            if (findings.Length > 0)
            {
                Assert.Contains("SYG9999", output, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void WriteAndReport_with_a_path_without_a_directory_writes_in_the_current_directory()
    {
        string root = Path.Combine(Path.GetTempPath(), "sy11a-git-test-writer-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(root);
        string previous = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(root);

            (int exitCode, _, _) = Write(ReportOf(CheckStatus.Clean), root, "plain.sarif");

            Assert.Equal(0, exitCode);
            Assert.True(File.Exists(Path.Combine(root, "plain.sarif")));
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolveOutputPath_without_an_output_is_the_default_path_in_the_repository_and_creates_nothing()
    {
        string root = Path.Combine(Path.GetTempPath(), "sy11a-git-test-resolve-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = CheckReportWriter.Writer.ResolveOutputPath(output: null, root);

            Assert.Equal(Path.Combine(root, "artifacts", "sy11a-git", "check.sarif"), path);
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void ResolveOutputPath_takes_a_relative_output_from_the_repository_and_keeps_a_rooted_one()
    {
        string root = Path.Combine(Path.GetTempPath(), "sy11a-git-test-resolve-" + Guid.NewGuid().ToString("N"));
        string rooted = Path.Combine(root, "elsewhere", "r.sarif");
        try
        {
            string relative = CheckReportWriter.Writer.ResolveOutputPath(Path.Combine("out", "r.sarif"), root);
            string kept = CheckReportWriter.Writer.ResolveOutputPath(rooted, root);

            Assert.Equal(Path.Combine(root, "out", "r.sarif"), relative);
            Assert.Equal(rooted, kept);
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
