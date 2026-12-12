using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The report writer of <c>sy11a-arch</c> goes through the shared link-safe write (#794): the default report directories are made by the
/// write and not by the path resolution, a link inside the tree on the report path is refused (SY-WORKSPACE, <c>sarif: none (...)</c>,
/// exit 2) for the default path and an explicit relative output alike, an explicit output wholly outside the tree is written, and the
/// report sections of the run are printed on a refusal as on a clean run.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class CheckReportWriterTests
{
    private const string Sections = "## Extra section\n\nextra text\n";

    private static CheckReport CleanReport()
        => new(CheckStatus.Clean, CheckExitCodes.For(CheckStatus.Clean), [], [], Problems: [], SourceLogs: []);

    private static (int ExitCode, string Output, string Error) Write(string outputPath, string root, string sections = "")
    {
        using ConsoleCapture console = new();
        int exitCode = CheckReportWriter.Writer.WriteAndReport(CleanReport(), outputPath, root, sections);
        return (exitCode, console.Output, console.Error);
    }

    [Fact]
    public void ResolveOutputPath_CreatesNothing()
    {
        using TempDirectory root = new();

        string path = CheckReportWriter.Writer.ResolveOutputPath(output: null, root.Path);

        Assert.Equal(root.Combine("artifacts", "sy11a-arch", "check.sarif"), path);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
    }

    [Fact]
    public void WriteAndReport_AFreshCloneGetsTheDefaultDirectoriesAndTheSarifPathAsTheLastLine()
    {
        using TempDirectory root = new();
        string path = CheckReportWriter.Writer.ResolveOutputPath(output: null, root.Path);

        (int exitCode, string output, string error) = Write(path, root.Path);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(path));
        Assert.Contains("sy11a-arch", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal("sarif: " + path, ReportRefusal.LastLine(output));
        Assert.Empty(error);
    }

    [Fact]
    public void WriteAndReport_TheReportSectionsGoBeforeTheSarifLine()
    {
        using TempDirectory root = new();
        string path = CheckReportWriter.Writer.ResolveOutputPath(output: null, root.Path);

        (_, string output, _) = Write(path, root.Path, Sections);

        string[] lines = output.TrimEnd().Split('\n', StringSplitOptions.TrimEntries);
        Assert.Equal("sarif: " + path, lines[^1]);
        Assert.Equal("extra text", lines[^2]);
    }

    [Fact]
    public void WriteAndReport_ALinkAtArtifactsInsideTheTreeIsRefusedAndTheSectionsStillPrint()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts -> {O}");
        string root = lab.Resolve("{R}");
        string path = CheckReportWriter.Writer.ResolveOutputPath(output: null, root);

        (int exitCode, string output, string error) = Write(path, root, Sections);

        ReportRefusal.AssertLinkRefused(lab, "sy11a-arch", exitCode, output, error);
        Assert.Contains("extra text", output, StringComparison.Ordinal);
    }

    [Fact]
    public void WriteAndReport_ALinkAtTheToolDirectoryInsideTheTreeIsRefused()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts/sy11a-arch -> {O}");
        string root = lab.Resolve("{R}");
        string path = CheckReportWriter.Writer.ResolveOutputPath(output: null, root);

        (int exitCode, string output, string error) = Write(path, root);

        ReportRefusal.AssertLinkRefused(lab, "sy11a-arch", exitCode, output, error);
    }

    [Fact]
    public void WriteAndReport_AnExplicitRelativeOutputThroughALinkInsideTheTreeIsRefused()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/reports -> {O}");
        string root = lab.Resolve("{R}");
        string path = CheckReportWriter.Writer.ResolveOutputPath(Path.Combine("reports", "r.sarif"), root);

        (int exitCode, string output, string error) = Write(path, root);

        ReportRefusal.AssertLinkRefused(lab, "sy11a-arch", exitCode, output, error);
    }

    [Fact]
    public void WriteAndReport_AnExplicitAbsoluteOutputWhollyOutsideTheTreeIsWritten()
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
