using Sy11a.Gate;

namespace Sy11a.Lint.SmallTests;

public sealed class MarkdownReportTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private string Render(int max = 5, params ToolProblem[] extra)
        => MarkdownReport.Render(_repo.Build(extra), _repo.Root, max);

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.TrimEntries);

    private static readonly string[] _referencedLines = ["- `Lib` (referenced)", "- `Other` (referenced)"];

    // One project with an MA0001 warning at each given file and line.
    private void AddWarnings(params (string File, int Line)[] at)
        => _ = _repo.AddProject("App", "net10.0", [.. at.Select(place => new Diag("MA0001", "warning", place.File, place.Line))]);

    [Fact]
    public void Clean_HeaderSaysClean()
    {
        _ = _repo.AddProject("App", "net10.0");

        Assert.Equal("sy11a-lint: clean", Lines(Render())[0]);
    }

    [Fact]
    public void ToolName_ReplacesTheHeaderPrefix()
    {
        _ = _repo.AddProject("App", "net10.0");

        string text = MarkdownReport.Render(_repo.Build(), _repo.Root, 5, "sy11a-test");

        Assert.Equal("sy11a-test: clean", Lines(text)[0]);
    }

    [Fact]
    public void ToolName_ReplacesTheErrorHeaderPrefix()
    {
        _ = _repo.AddRaw("App", "net10.0", content: null);

        string text = MarkdownReport.Render(_repo.Build(new ToolProblem("SY-BUILD", "x")), _repo.Root, 5, "sy11a-test");

        Assert.Equal("sy11a-test: could not check", Lines(text)[0]);
    }

    [Fact]
    public void Findings_HeaderCountsFindingsAndRules()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0",
            new Diag("MA0001", "warning", file, 1),
            new Diag("MA0001", "warning", file, 2),
            new Diag("MA0002", "warning", file, 3));

        Assert.Equal("sy11a-lint: 3 findings in 2 rules", Lines(Render())[0]);
    }

    [Fact]
    public void SingleFinding_HeaderIsSingular()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));

        Assert.Equal("sy11a-lint: 1 finding in 1 rule", Lines(Render())[0]);
    }

    [Fact]
    public void Error_HeaderSaysCouldNotCheckAndListsProblems()
    {
        _ = _repo.AddRaw("App", "net10.0", content: null);

        string text = Render(5, new ToolProblem("SY-BUILD", "restore failed"));

        Assert.Equal("sy11a-lint: could not check", Lines(text)[0]);
        Assert.Contains("SY-BUILD: restore failed", text, StringComparison.Ordinal);
        Assert.Contains("SY-NOSARIF: App (net10.0)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void OneSectionPerRule_WithTitleAndLocations()
    {
        string a = _repo.WriteSource("A.cs", "x");
        string b = _repo.WriteSource("B.cs", "x");
        _ = _repo.AddProject("App", "net10.0",
            new Diag("MA0002", "warning", b, 1, 1, "second"),
            new Diag("MA0001", "warning", a, 1, 1, "first"),
            new Diag("MA0001", "warning", b, 1, 1, "first b"));

        string[] lines = Lines(Render());

        string[] sections = [.. lines.Where(l => l.StartsWith("## ", StringComparison.Ordinal))];
        Assert.Equal(["## `MA0001`: Title of MA0001", "## `MA0002`: Title of MA0002"], sections);
        Assert.Contains("- `A.cs`:1: first", lines, StringComparer.Ordinal);
        Assert.Contains("- `B.cs`:1: first b", lines, StringComparer.Ordinal);
        Assert.Contains("- `B.cs`:1: second", lines, StringComparer.Ordinal);
    }

    private void AddFinding(string catalogJson)
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));
        _repo.Catalog = RuleCatalog.Parse(catalogJson);
    }

    [Fact]
    public void RuleWithWhy_PrintsWhyNotDoInlineAndOmitsDescription()
    {
        AddFinding(/*lang=json,strict*/ """
            {"rules":[{"id":"MA0001","title":"T","description":"Catalog description",
              "text":{"why":"Because.","do":"var a = 1;","not":"var b = 2;"}}]}
            """);

        string[] lines = Lines(Render());

        int why = Array.IndexOf(lines, "Why: Because.");
        Assert.True(why > 0);
        Assert.Equal("Not: `var b = 2;`", lines[why + 1]);
        Assert.Equal("Do: `var a = 1;`", lines[why + 2]);
        Assert.DoesNotContain("Catalog description", lines, StringComparer.Ordinal);
        Assert.DoesNotContain("Full text of MA0001", lines, StringComparer.Ordinal);
    }

    [Fact]
    public void RuleWithWhy_MultiLineSnippetsAreIndentedBlocks()
    {
        AddFinding(/*lang=json,strict*/ """
            {"rules":[{"id":"MA0001","title":"T",
              "text":{"why":"Because.","do":"line one\nline two","not":"bad one\nbad two"}}]}
            """);

        string text = Render();

        Assert.Contains("Why: Because.\nNot:\n    bad one\n    bad two\nDo:\n    line one\n    line two\n", text.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void RuleWithoutWhy_PrintsDescription()
    {
        AddFinding(/*lang=json,strict*/ """{"rules":[{"id":"MA0001","title":"T","description":"Catalog description"}]}""");

        string text = Render();

        Assert.Contains("Catalog description", Lines(text), StringComparer.Ordinal);
        Assert.DoesNotContain("Why:", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SnippetLine_FollowsLocation()
    {
        string file = _repo.WriteSource("A.cs", "first line", "    var bad = 1;", "third");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file, 2, 5, "bad"));

        string[] lines = Lines(Render());

        int index = Array.IndexOf(lines, "- `A.cs`:2: bad");
        Assert.True(index >= 0);
        Assert.Equal("`var bad = 1;`", lines[index + 1]);
    }

    [Fact]
    public void FindingWithoutLocation_RendersWithoutSnippet()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file, Message: "global", NoLocation: true));

        string text = Render();

        Assert.Contains("global", text, StringComparison.Ordinal);
        Assert.StartsWith("sy11a-lint: 1 finding", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Cap_ShowsLimitAndSummarisesRestWithDistinctSortedFiles()
    {
        string a = _repo.WriteSource("a.cs", "x");
        string b = _repo.WriteSource("b.cs", "x");
        string c = _repo.WriteSource("c.cs", "x");
        AddWarnings((a, 1), (a, 2), (c, 1), (b, 1), (c, 2));

        string[] lines = Lines(Render(max: 2));

        Assert.Equal(2, lines.Count(l => l.StartsWith("- ", StringComparison.Ordinal)));
        Assert.Contains("+3 more in `b.cs`, `c.cs`", lines, StringComparer.Ordinal);
    }

    [Fact]
    public void NoCapLine_WhenAllLocationsFit()
    {
        string a = _repo.WriteSource("a.cs", "x");
        AddWarnings((a, 1), (a, 2));

        Assert.DoesNotContain("more in", Render(max: 2), StringComparison.Ordinal);
    }

    private static Finding Note(string path, int line)
    {
        return new Finding(
            "SYT-DELETED",
            "note",
            "test C.A was removed",
            path,
            line,
            1,
            line,
            1,
            [],
            []);
    }

    [Fact]
    public void NoteFinding_IsListedUnderReportOnlyBelowTheErrors()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "error", file, Message: "gate failure"));
        CheckReport report = _repo.Build();
        report = report with { Findings = [.. report.Findings, Note("T.cs", 7)] };

        string[] lines = Lines(MarkdownReport.Render(report, _repo.Root));

        int error = Array.IndexOf(lines, "## `MA0001`: Title of MA0001");
        int reportOnly = Array.IndexOf(lines, "## Report only (does not fail the gate)");
        int note = Array.IndexOf(lines, "## `SYT-DELETED`: SYT-DELETED");
        Assert.True(error >= 0);
        Assert.True(reportOnly > error);
        Assert.True(note > reportOnly);
        Assert.Contains("- `A.cs`:1: gate failure", lines[error..reportOnly], StringComparer.Ordinal);
        Assert.Contains("- `T.cs`:7: test C.A was removed", lines[note..], StringComparer.Ordinal);
        Assert.DoesNotContain("- `T.cs`:7: test C.A was removed", lines[..reportOnly], StringComparer.Ordinal);
    }

    [Fact]
    public void OnlyNotes_HaveNoErrorSection()
    {
        _ = _repo.AddProject("App", "net10.0");
        CheckReport report = _repo.Build() with { Findings = [Note("T.cs", 7)] };

        string[] lines = Lines(MarkdownReport.Render(report, _repo.Root));

        string[] sections = [.. lines.Where(l => l.StartsWith("## ", StringComparison.Ordinal))];
        Assert.Equal(["## Report only (does not fail the gate)", "## `SYT-DELETED`: SYT-DELETED"], sections);
    }

    private static RunProject Selected(string name, string reason, string? via = null) =>
        new(name, name + "/" + name + ".csproj", reason, via);

    private string RenderAffected(string? fullReason, params RunProject[] selected)
    {
        _ = _repo.AddProject("App", "net10.0");
        CheckRunInfo run = new("affected", "origin/master", "0123456789abcdef", ["a.cs"], fullReason, selected, BuildSeconds: null);

        return MarkdownReport.Render(_repo.Build() with { Run = run }, _repo.Root);
    }

    [Fact]
    public void AffectedRunWithAFullReason_PrintsFullReasonChangedAfterTheAffectedHeader()
    {
        string[] lines = Lines(RenderAffected("Directory.Build.props", Selected("App", "changed")));

        int header = Array.FindIndex(lines, l => l.StartsWith("affected: ", StringComparison.Ordinal));
        Assert.True(header >= 0);
        Assert.Equal("affected: 1 project(s) vs `origin/master` (0123456), 1 changed file", lines[header]);
        Assert.Equal("full: `Directory.Build.props` changed", lines[header + 1]);
        Assert.Equal("- `App` (changed)", lines[header + 2]);
    }

    [Fact]
    public void AffectedRunWithoutAFullReason_PrintsNoFullLine()
    {
        string text = RenderAffected(fullReason: null, Selected("App", "changed"));

        Assert.DoesNotContain("full:", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectWithoutAVia_PrintsItsReasonNeverEmptyVia()
    {
        string text = RenderAffected(fullReason: null,
            Selected("Lib", "referenced"),
            Selected("Other", "referenced", via: string.Empty));

        Assert.All(_referencedLines, line => Assert.Contains(line, Lines(text), StringComparer.Ordinal));
        Assert.DoesNotContain("(via )", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectWithAVia_PrintsVia()
    {
        string text = RenderAffected(fullReason: null, Selected("App", "referenced", via: "Lib"));

        Assert.Contains("- `App` (via `Lib`)", Lines(text), StringComparer.Ordinal);
    }

    private string RenderWithOtherConfigurations(IReadOnlyList<RunOtherConfiguration>? otherConfigurations)
        => MarkdownReport.Render(_repo.BuildFullRun(otherConfigurations), _repo.Root);

    [Fact]
    public void OtherConfigurations_AreListedOneLinePerProjectAndConfiguration_BelowTheBuildSeconds()
    {
        string text = RenderWithOtherConfigurations(
        [
            new RunOtherConfiguration("Lib", "Lib/Lib.csproj", "Release"),
            new RunOtherConfiguration("Lib", "Lib/Lib.csproj", "Staging"),
        ]);

        string[] lines = Lines(text);
        int header = Array.IndexOf(lines, "other configurations (listed, not gated):");
        Assert.True(header >= 0);
        Assert.Equal("- `Lib` (`Release`) `Lib/Lib.csproj`", lines[header + 1]);
        Assert.Equal("- `Lib` (`Staging`) `Lib/Lib.csproj`", lines[header + 2]);
        Assert.True(header > Array.FindIndex(lines, l => l.StartsWith("build: ", StringComparison.Ordinal)));
    }

    [Fact]
    public void WithoutOtherConfigurations_NoSectionIsPrinted()
    {
        Assert.DoesNotContain("other configurations", RenderWithOtherConfigurations(otherConfigurations: null), StringComparison.Ordinal);
        Assert.DoesNotContain("other configurations", RenderWithOtherConfigurations([]), StringComparison.Ordinal);
    }

    [Fact]
    public void FindingWithAnEmptyPathAndNoProjects_RendersAsTheMessageAlone()
    {
        string file = _repo.WriteSource("a.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file, Message: "something is off"));
        CheckReport report = _repo.Build();
        Finding bare = Assert.Single(report.Findings) with
        {
            Path = string.Empty,
            StartLine = 0,
            StartColumn = 0,
            EndLine = 0,
            EndColumn = 0,
            Projects = [],
        };

        string[] lines = Lines(MarkdownReport.Render(report with { Findings = [bare] }, _repo.Root));

        Assert.Contains("- something is off", lines, StringComparer.Ordinal);
        Assert.DoesNotContain(lines, l => l.StartsWith("- :", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains(":0:", StringComparison.Ordinal));
    }
}
