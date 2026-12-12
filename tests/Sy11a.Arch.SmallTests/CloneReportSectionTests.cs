using System.Globalization;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The report-only sections about duplicates (0004 R-011, R-040, R-041, R-042): the <c>--full</c> Type 1/2 list, the Type 3 advisory list and the structural candidates.
/// </summary>
public sealed class CloneReportSectionTests
{
    private const string FullHeading = "### Duplicates (Type 1/2, full repository)";

    private const string FullDescription = "Sorted by tokens descending; only the largest are listed. New clones in changed lines are reported as `SYA1201` findings in `--affected`; here, every Type 1/2 clone of the repository is shown.";

    private const string AdvisoryHeading = "### Advisory: Type 3 clones in changed lines";

    private const string AdvisoryDescription = "Near-duplicates (a few lines differ) that touch changed lines. For review; never a finding.";

    private const string StructuralHeading = "### Advisory: structural candidates";

    private const string StructuralDescription = "Types sharing a base type (other than `object`) or an interface with a changed type, whose member-name Jaccard similarity is >= 0.50. For review; never a finding.";

    private const string CloneHeader = "| Kind | Tokens | Lines | First | Second |\n|---|---|---|---|---|";

    private static string Lf(string text) => text.ReplaceLineEndings("\n");

    private static CloneRow Row(string kind = "exact", int tokens = 120, int lines = 30, string first = "src/A.cs", int firstStart = 10, int firstEnd = 39, string second = "src/B.cs", int secondStart = 5, int secondEnd = 34)
        => new(kind, tokens, lines, first, firstStart, firstEnd, second, secondStart, secondEnd);

    private static CloneRow[] Numbered(int count)
    {
        return
        [
            .. Enumerable.Range(0, count).Select(i => Row(
                first: string.Create(CultureInfo.InvariantCulture, $"src/F{i:00}.cs"),
                second: string.Create(CultureInfo.InvariantCulture, $"src/S{i:00}.cs"))),
        ];
    }

    [Fact]
    public void RenderFull_WithNoClonesSaysSo()
    {
        string markdown = Lf(CloneReportSection.RenderFull([]));

        Assert.Equal($"\n{FullHeading}\n{FullDescription}\nNo Type 1/2 clones.\n", markdown);
    }

    [Fact]
    public void RenderFull_OneCloneIsOneRowWithTheExactMarkdown()
    {
        string markdown = Lf(CloneReportSection.RenderFull([Row()]));

        Assert.Equal(
            $"\n{FullHeading}\n{FullDescription}\n{CloneHeader}\n| Type 1 | 120 | 30 | src/A.cs:10-39 | src/B.cs:5-34 |\n",
            markdown);
    }

    [Fact]
    public void RenderFull_ShowsTheKindAsTypeOneOrTypeTwo()
    {
        string markdown = Lf(CloneReportSection.RenderFull([Row("exact"), Row("renamed", first: "src/C.cs", second: "src/D.cs")]));

        Assert.Contains("| Type 1 | 120 | 30 | src/A.cs:10-39 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| Type 2 | 120 | 30 | src/C.cs:10-39 |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("exact", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("renamed", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderFull_ASingleLineSideShowsOnlyTheLine()
    {
        string markdown = Lf(CloneReportSection.RenderFull([Row(firstStart: 7, firstEnd: 7, secondStart: 9, secondEnd: 8)]));

        Assert.Contains("| src/A.cs:7 | src/B.cs:9 |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderFull_ExactlyTheLimitShowsEveryRowAndNoFooter()
    {
        string markdown = Lf(CloneReportSection.RenderFull(Numbered(JscpdPolicy.ReportedCloneLimit)));

        Assert.Equal(JscpdPolicy.ReportedCloneLimit, markdown.Split('\n').Count(static line => line.StartsWith("| Type 1 |", StringComparison.Ordinal)));
        Assert.DoesNotContain(" more", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderFull_MoreThanTheLimitShowsTheFirstRowsAndAMoreFooter()
    {
        const int total = JscpdPolicy.ReportedCloneLimit + 3;

        string markdown = Lf(CloneReportSection.RenderFull(Numbered(total)));

        string[] rows = [.. markdown.Split('\n').Where(static line => line.StartsWith("| Type 1 |", StringComparison.Ordinal))];
        Assert.Equal(JscpdPolicy.ReportedCloneLimit, rows.Length);
        Assert.Contains("src/F00.cs", rows[0], StringComparison.Ordinal);
        Assert.Contains("src/F19.cs", rows[^1], StringComparison.Ordinal);
        Assert.DoesNotContain("src/F20.cs", markdown, StringComparison.Ordinal);
        Assert.EndsWith("\n3 more\n", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderFull_APipeInAPathIsEscaped()
    {
        string markdown = Lf(CloneReportSection.RenderFull([Row(first: "src/a|b.cs", second: "src/c|d.cs")]));

        Assert.Contains("| src/a\\|b.cs:10-39 | src/c\\|d.cs:5-34 |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderFull_ANewlineInAPathBecomesASpace()
    {
        string markdown = Lf(CloneReportSection.RenderFull([Row(first: "src/a\nb.cs")]));

        Assert.Contains("| src/a b.cs:10-39 |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderAffected_WithNothingSaysSoUnderBothHeadings()
    {
        string markdown = Lf(CloneReportSection.RenderAffected([], []));

        Assert.Equal(
            $"\n{AdvisoryHeading}\n{AdvisoryDescription}\nNo Type 3 clones in changed lines.\n"
            + $"\n{StructuralHeading}\n{StructuralDescription}\nNo candidates above the threshold.\n",
            markdown);
    }

    [Fact]
    public void RenderAffected_OneAdvisoryCloneAndOneCandidateAreRowsWithTheExactMarkdown()
    {
        CloneRow advisory = Row("similar", tokens: 90, lines: 21, first: "src/Old.cs", firstStart: 10, firstEnd: 30, second: "src/New.cs", secondStart: 5, secondEnd: 25);
        StructuralCandidate candidate = new("T:Root", "src/Root.cs", "Root", "T:Other", "src/Other.cs", "Other", 2.0 / 3.0);

        string markdown = Lf(CloneReportSection.RenderAffected([advisory], [candidate]));

        Assert.Equal(
            $"\n{AdvisoryHeading}\n{AdvisoryDescription}\n{CloneHeader}\n| similar | 90 | 21 | src/Old.cs:10-30 | src/New.cs:5-25 |\n"
            + $"\n{StructuralHeading}\n{StructuralDescription}\n| Score | First | Second |\n|---|---|---|\n| 0.667 | Root (src/Root.cs) | Other (src/Other.cs) |\n",
            markdown);
    }

    [Fact]
    public void RenderAffected_TheAdvisoryKindStaysTheRawJscpdKind()
    {
        string markdown = Lf(CloneReportSection.RenderAffected([Row("similar"), Row("gap", first: "src/C.cs")], []));

        Assert.Contains("| similar | 120 | 30 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| gap | 120 | 30 |", markdown, StringComparison.Ordinal);
        Assert.Contains("No candidates above the threshold.", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("No Type 3 clones", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderAffected_ACandidateWithoutAdvisoryClonesKeepsTheAdvisoryEmptyMessage()
    {
        string markdown = Lf(CloneReportSection.RenderAffected([], [new StructuralCandidate("T:R", "src/R.cs", "R", "T:O", "src/O.cs", "O", 0.5)]));

        Assert.Contains("No Type 3 clones in changed lines.", markdown, StringComparison.Ordinal);
        Assert.Contains("| 0.500 | R (src/R.cs) | O (src/O.cs) |", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("No candidates", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderAffected_APipeInAPathOrATypeNameIsEscaped()
    {
        StructuralCandidate candidate = new("T:A", "src/a|b.cs", "A|B", "T:C", "src/c.cs", "C", 0.75);

        string markdown = Lf(CloneReportSection.RenderAffected([Row("gap", first: "src/x|y.cs")], [candidate]));

        Assert.Contains("| src/x\\|y.cs:10-39 |", markdown, StringComparison.Ordinal);
        Assert.Contains("| 0.750 | A\\|B (src/a\\|b.cs) | C (src/c.cs) |", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderAffected_TheAdvisoryTableIsBeforeTheStructuralTable()
    {
        string markdown = Lf(CloneReportSection.RenderAffected([], []));

        Assert.True(markdown.IndexOf(AdvisoryHeading, StringComparison.Ordinal) < markdown.IndexOf(StructuralHeading, StringComparison.Ordinal));
    }
}
