namespace Sy11a.Gate.Tests;

/// <summary>
/// The switch of the source snippets (case 0013 R-013): by default the Markdown report reads the matched line of a file
/// finding under the repository root and prints it, as every gate's report did before; a gate that binds it off - the
/// opsec gate, whose matched line is the leak itself - gets no snippet in any path of the shared flow: the Markdown render,
/// the landed SARIF write, the refused write, the report without SARIF and the unknown-root report. Every row runs with
/// the switch left at its default (null), on and off.
/// </summary>
public sealed class SourceSnippetSwitchTests
{
    internal const string ToolName = "sy11a-fake";

    internal const string Snippet = "zzqsnippet = 1;";

    internal static CheckReport ReportOf(string level = "error")
    {
        Finding finding = new("SYZ0001", level, "the message", "src/A.cs", 2, 1, 2, 5, [], []);
        return new(CheckStatus.Findings, ExitCode: 1, Rules: [], Findings: [finding], Problems: [], SourceLogs: [], Run: null, Sections: null);
    }

    internal static TempDirectory RepositoryWithTheLine()
    {
        TempDirectory root = new();
        _ = root.WriteFile(Path.Combine("src", "A.cs"), "line one\n" + Snippet + "\nline three\n");
        return root;
    }

    // Whether a report printed with the switch at `show` (null: the default) must carry the snippet.
    private static void AssertSnippet(bool? show, string printed)
    {
        Assert.Contains("- `src/A.cs`:2: the message", printed, StringComparison.Ordinal);
        Assert.Equal(show is not false, printed.Contains("    `" + Snippet + "`", StringComparison.Ordinal));
    }

    private sealed class Run
    {
        public StringWriter Stdout { get; } = new();

        public StringWriter Stderr { get; } = new();

        public SarifReportTool Tool => new(ToolName, "1.2.3", Stdout, Stderr);
    }

    [Theory]
    [InlineData(null, "error")]
    [InlineData(true, "error")]
    [InlineData(false, "error")]
    [InlineData(null, "note")]
    [InlineData(false, "note")]
    public void Markdown_PrintsTheMatchedLineUnlessTheSwitchIsOff(bool? show, string level)
    {
        using TempDirectory root = RepositoryWithTheLine();

        string markdown = show is { } given
            ? MarkdownReport.Render(ReportOf(level), root.Path, showSourceSnippets: given)
            : MarkdownReport.Render(ReportOf(level), root.Path);

        AssertSnippet(show, markdown);
    }

    [Fact]
    public void Markdown_WithSnippetsOffAndOn_DiffersOnlyByTheSnippetLine()
    {
        using TempDirectory root = RepositoryWithTheLine();

        string[] on = MarkdownReport.Render(ReportOf(), root.Path).ReplaceLineEndings("\n").Split('\n');
        string[] off = MarkdownReport.Render(ReportOf(), root.Path, showSourceSnippets: false).ReplaceLineEndings("\n").Split('\n');

        Assert.Equal(off, on.Where(static line => !line.Contains("zzqsnippet", StringComparison.Ordinal)), StringComparer.Ordinal);
        Assert.Equal(on.Length - 1, off.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public void WriteAndReport_PrintsTheSnippetUnlessTheSwitchIsOff_AndTheSarifNeverHoldsIt(bool? show)
    {
        using TempDirectory root = RepositoryWithTheLine();
        Run run = new();
        string output = SarifReportFile.ResolveOutputPath(output: null, root.Path, run.Tool, "check.sarif");

        int exit = show is { } given
            ? SarifReportFile.WriteAndReport(ReportOf(), output, root.Path, run.Tool, showSourceSnippets: given)
            : SarifReportFile.WriteAndReport(ReportOf(), output, root.Path, run.Tool);

        Assert.Equal(1, exit);
        AssertSnippet(show, run.Stdout.ToString());
        Assert.DoesNotContain("zzqsnippet", File.ReadAllText(output), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void ARefusedWrite_PrintsTheSnippetInTheErrorReportUnlessTheSwitchIsOff(bool? show)
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts -> {O}");
        string root = lab.Resolve("{R}");
        _ = Directory.CreateDirectory(Path.Combine(root, "src"));
        File.WriteAllText(Path.Combine(root, "src", "A.cs"), "line one\n" + Snippet + "\n");
        Run run = new();
        string output = SarifReportFile.ResolveOutputPath(output: null, root, run.Tool, "check.sarif");

        int exit = show is { } given
            ? SarifReportFile.WriteAndReport(ReportOf(), output, root, run.Tool, showSourceSnippets: given)
            : SarifReportFile.WriteAndReport(ReportOf(), output, root, run.Tool);

        Assert.Equal(2, exit);
        Assert.Contains("SY-WORKSPACE", run.Stdout.ToString(), StringComparison.Ordinal);
        AssertSnippet(show, run.Stdout.ToString());
        Assert.DoesNotContain("zzqsnippet", run.Stderr.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReportWithoutSarif_PrintsTheSnippetOnlyWhenItIsOn(bool show)
    {
        using TempDirectory root = RepositoryWithTheLine();
        Run run = new();

        _ = SarifReportFile.ReportWithoutSarif(ReportOf(), root.Path, "no root", run.Tool, show);

        AssertSnippet(show, run.Stdout.ToString());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void WriteForUnknownRoot_PrintsTheSnippetOnlyWhenItIsOn(bool show, bool fullyQualifiedOutput)
    {
        using TempDirectory start = RepositoryWithTheLine();
        Run run = new();
        string? output = fullyQualifiedOutput ? start.Combine("out", "x.sarif") : null;

        _ = SarifReportFile.WriteForUnknownRoot(ReportOf(), output, start.Path, run.Tool, show);

        AssertSnippet(show, run.Stdout.ToString());
    }
}
