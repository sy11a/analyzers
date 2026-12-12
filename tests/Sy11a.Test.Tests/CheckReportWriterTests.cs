using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

/// <summary>
/// The report writer of <c>sy11a-test check</c> goes through the shared link-safe write (#794): the default report directories are made by
/// the write and not by the path resolution, a link inside the tree on the report path is refused (SY-WORKSPACE, <c>sarif: none (...)</c>)
/// for the default path and an explicit relative output alike, an explicit output wholly outside the tree is written, and the refusal's
/// exit code 2, not the report's own, is what the caller gets.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class CheckReportWriterTests
{
    private const string Sections = "## Extra section\n\nextra text\n";

    private static Finding ErrorFinding()
        => new("SYT-0001", "error", "a finding", "src/A/a.cs", 1, 1, 1, 2, ["src/A/A.csproj"], ["net10.0"]);

    private static (int ExitCode, string Output, string Error) Write(string outputPath, string root, IReadOnlyList<Finding>? findings = null, string sections = "")
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        using StringWriter stdout = new();
        using StringWriter stderr = new();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            int exitCode = CheckReportWriter.WriteFinalReport(
                "full", changeSet: null, fullReason: null, selectedRunProjects: [], findings ?? [], problems: [],
                nothingAffected: false, buildSeconds: null, outputPath, root, sections);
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

        string path = CheckReportWriter.Writer.ResolveOutputPath(output: null, root.Path);

        Assert.Equal(root.Combine("artifacts", "sy11a-test", "check.sarif"), path);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
    }

    [Fact]
    public void ResolveOutputPath_TakesARelativeOutputFromTheRootAndKeepsAnAbsoluteOne()
    {
        using TempDirectory root = new();
        string absolute = root.Combine("elsewhere", "r.sarif");

        Assert.Equal(root.Combine("out", "r.sarif"), CheckReportWriter.Writer.ResolveOutputPath(Path.Combine("out", "r.sarif"), root.Path));
        Assert.Equal(absolute, CheckReportWriter.Writer.ResolveOutputPath(absolute, root.Path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
    }

    [Fact]
    public void WriteFinalReport_AFreshCloneGetsTheDefaultDirectoriesAndTheSarifPathAsTheLastLine()
    {
        using TempDirectory root = new();
        string path = CheckReportWriter.Writer.ResolveOutputPath(output: null, root.Path);

        (int exitCode, string output, string error) = Write(path, root.Path, sections: Sections);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(path));
        Assert.Contains("sy11a-test", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal("sarif: " + path, ReportRefusal.LastLine(output));
        Assert.Contains("extra text", output, StringComparison.Ordinal);
        Assert.Empty(error);
    }

    [Fact]
    public void WriteFinalReport_ALinkAtArtifactsInsideTheTreeIsRefusedAndTheCallerGetsTwoNotTheCleanExitCode()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts -> {O}");
        string root = lab.Resolve("{R}");
        string path = CheckReportWriter.Writer.ResolveOutputPath(output: null, root);

        (int exitCode, string output, string error) = Write(path, root, sections: Sections);

        ReportRefusal.AssertLinkRefused(lab, "sy11a-test", exitCode, output, error);
        Assert.Contains("extra text", output, StringComparison.Ordinal);
    }

    [Fact]
    public void WriteFinalReport_ARefusalOfAReportWithFindingsIsTwoNotOne()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts/sy11a-test -> {O}");
        string root = lab.Resolve("{R}");
        string path = CheckReportWriter.Writer.ResolveOutputPath(output: null, root);

        (int exitCode, string output, string error) = Write(path, root, [ErrorFinding()]);

        ReportRefusal.AssertLinkRefused(lab, "sy11a-test", exitCode, output, error);
    }

    [Fact]
    public void WriteFinalReport_AnExplicitRelativeOutputThroughALinkInsideTheTreeIsRefused()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/reports -> {O}");
        string root = lab.Resolve("{R}");
        string path = CheckReportWriter.Writer.ResolveOutputPath(Path.Combine("reports", "r.sarif"), root);

        (int exitCode, string output, string error) = Write(path, root);

        ReportRefusal.AssertLinkRefused(lab, "sy11a-test", exitCode, output, error);
    }

    [Fact]
    public void WriteFinalReport_AnExplicitAbsoluteOutputWhollyOutsideTheTreeIsWritten()
    {
        using TempDirectory root = new();
        using TempDirectory outside = new();
        string path = CheckReportWriter.Writer.ResolveOutputPath(outside.Combine("out", "r.sarif"), root.Path);

        (int exitCode, string output, _) = Write(path, root.Path);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(path));
        Assert.Equal("sarif: " + path, ReportRefusal.LastLine(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
    }
}
