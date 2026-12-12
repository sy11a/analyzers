using Markdig;

namespace Sy11a.Gate.Tests;

/// <summary>
/// Text of the repository in a Markdown report (#758, #754): a line feed, an escape and a bidi control in it become
/// '?', so the value stays inside its own report line and cannot forge another. A message may span lines on purpose;
/// its later lines are indented by four spaces. A token a reader copies (a path, a name, a rule id, a fix command) is
/// a code span that holds the token exactly; free text (a message, a reason, a title) is escaped Markdown. Neither
/// renders as a link, as HTML or as emphasis.
/// </summary>
public sealed class MarkdownReportHostileTextTests
{
    private const string Hostile = "a\nFORGED\u001b[31mc\U0000202Ed";
    private const string ShownCode = "`a?FORGED?[31mc?d`";
    private const string ShownEscaped = "a?FORGED?\\[31mc?d";
    private const string ShownFirst = "a";
    private const string ShownRest = "    FORGED?\\[31mc?d";

    // Text with every kind of inline markup: a backtick, a link, HTML, emphasis both ways and a table pipe.
    private const string Markup = "a`b [x](u) <b>c</b> *d* _e_ |f";

    // Markup as a code span: the fence is two backticks, so the backtick inside cannot close it.
    private const string MarkupCode = "``a`b [x](u) <b>c</b> *d* _e_ |f``";

    // Markup as escaped Markdown.
    private const string MarkupText = @"a\`b \[x\](u) \<b\>c\</b\> \*d\* \_e\_ \|f";

    // Markup as the rendered HTML shows it, inside a code element or as plain text.
    private const string MarkupHtml = "a`b [x](u) &lt;b&gt;c&lt;/b&gt; *d* _e_ |f";

    // A pipeline close to what a forge renders: pipe tables, strikethrough, bare links and task lists on.
    private static readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseAutoLinks()
        .UseTaskLists()
        .Build();

    private static CheckReport ReportOf(
        IReadOnlyList<Finding>? findings = null,
        CheckReportSections? sections = null,
        CheckRunInfo? run = null,
        IReadOnlyList<ToolProblem>? problems = null,
        IReadOnlyList<RuleInfo>? rules = null)
    {
        return new CheckReport(
            findings is { Count: > 0 } ? CheckStatus.Findings : CheckStatus.Clean,
            ExitCode: 1,
            Rules: rules ?? [],
            Findings: findings ?? [],
            Problems: problems ?? [],
            SourceLogs: [],
            Run: run,
            Sections: sections);
    }

    private static Finding FindingOf(string path, string message, IReadOnlyList<string>? projects = null, FindingDetails? details = null) =>
        new("SYG0001", "error", message, path, StartLine: 3, StartColumn: 1, EndLine: 3, EndColumn: 5, projects ?? [], TargetFrameworks: [], details);

    private static Finding FindingOf(string path, string message, string ruleId) =>
        new(ruleId, "error", message, path, StartLine: 3, StartColumn: 1, EndLine: 3, EndColumn: 5, Projects: [], TargetFrameworks: [], Details: null);

    private static RunProject ProjectOf(string name, string reason = "changed", string? via = null) =>
        new(name, Path: "p.csproj", reason, via);

    private static CheckRunInfo RunOf(string mode = "affected", string? baseRef = "main", string? fullReason = null, IReadOnlyList<RunProject>? projects = null) =>
        new(mode, baseRef, BaseSha: "0123456789", ChangedFiles: ["a.cs"], fullReason, projects, BuildSeconds: null);

    private static CheckReport AffectedReport(string text)
        => ReportOf(run: RunOf(baseRef: text, fullReason: text, projects: [ProjectOf(text), ProjectOf("q", "ref", text), ProjectOf("r", text)]));

    private static CheckReport OtherConfigurationReport(string text)
    {
        return ReportOf(run: new CheckRunInfo("full", BaseRef: null, BaseSha: null, ChangedFiles: null, FullReason: null, SelectedProjects: null, BuildSeconds: null,
            OtherConfigurations: [new RunOtherConfiguration(text, text, text)]));
    }

    private static string Render(CheckReport report, string repositoryRoot = "/repo", int maxLocationsPerRule = 5)
        => MarkdownReport.Render(report, repositoryRoot, maxLocationsPerRule).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static void AssertContainsLines(string text, string[] expected)
        => Assert.Contains("\n" + string.Join('\n', expected) + "\n", "\n" + text, StringComparison.Ordinal);

    private static void AssertLacks(string text, params string[] parts)
        => Assert.All(parts, part => Assert.DoesNotContain(part, text, StringComparison.Ordinal));

    // Renders the report, checks the expected lines appear one after the other, and that no line is forged: none starts
    // with the sentinel and none carries an escape or a bidi control.
    private static void AssertLines(CheckReport report, params string[] expected)
    {
        string text = Render(report);

        AssertContainsLines(text, expected);
        Assert.DoesNotContain(text.Split('\n'), line => line.StartsWith("FORGED", StringComparison.Ordinal));
        AssertLacks(text, "\u001b", "\U0000202E");
    }

    // Checks the expected lines appear one after the other in the raw text, that a Markdown reader shows the text and
    // no markup (no link, no HTML, no emphasis, no table, no heading but the report's own), and that every expected
    // code span renders as a code element that holds the markup text exactly.
    private static void AssertInert(string text, int codeSpans, params string[] expected)
    {
        AssertContainsLines(text, expected);

        string html = Markdown.ToHtml(text, _pipeline);

        AssertLacks(html, "<a", "<b>", "<em>", "<strong>", "<del>", "<table>", "<h1", "<h3", "<pre>");
        Assert.Contains(MarkupHtml, html, StringComparison.Ordinal);
        Assert.Equal(codeSpans, CountOf(html, "<code>" + MarkupHtml + "</code>"));
    }

    private static void AssertInert(CheckReport report, int codeSpans, params string[] expected)
        => AssertInert(Render(report), codeSpans, expected);

    private static int CountOf(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public void Setting_HeaderLine_IsCleaned()
    {
        AssertLines(
            ReportOf(sections: new CheckReportSections(Settings: [new ReportSetting("k", "d", "v", Ceiling: null, HeaderLine: Hostile)], NotChecked: null, Advisory: null)),
            $"- setting: {ShownEscaped} (sy11a-analyzers.json)");
    }

    [Fact]
    public void Advisory_Message_And_Detail_AreCleaned()
    {
        CheckReport report = ReportOf(sections: new CheckReportSections(Settings: null, NotChecked: null, Advisory: [new AdvisorySignal("kind", Path: null, Line: 0, Message: Hostile, Detail: Hostile)]));

        AssertLines(report, $"- kind: {ShownEscaped}", $"  {ShownEscaped}");
    }

    [Fact]
    public void Advisory_Path_IsCleaned()
    {
        CheckReport report = ReportOf(sections: new CheckReportSections(Settings: null, NotChecked: null, Advisory: [new AdvisorySignal("kind", Path: Hostile, Line: 4, Message: "m", Detail: null)]));

        AssertLines(report, $"- kind {ShownCode}:4: m");
    }

    [Fact]
    public void NotChecked_Reason_IsCleaned()
        => AssertLines(ReportOf(sections: new CheckReportSections(Settings: null, NotChecked: [new NotCheckedRule("SYG9", Hostile)], Advisory: null)), $"- `SYG9`: {ShownEscaped}");

    [Fact]
    public void FullReason_IsCleaned_InFullMode()
        => AssertLines(ReportOf(run: RunOf("full", fullReason: Hostile)), $"full: {ShownCode} changed");

    [Fact]
    public void AffectedSection_BaseRef_FullReason_AndProjectNames_AreCleaned()
    {
        CheckReport report = AffectedReport(Hostile);

        AssertLines(
            report,
            $"affected: 3 project(s) vs {ShownCode} (0123456), 1 changed file",
            $"full: {ShownCode} changed",
            $"- {ShownCode} (changed)",
            $"- `q` (via {ShownCode})",
            $"- `r` ({ShownEscaped})");
    }

    [Fact]
    public void OtherConfiguration_IsCleaned()
        => AssertLines(OtherConfigurationReport(Hostile), $"- {ShownCode} ({ShownCode}) {ShownCode}");

    [Fact]
    public void ToolProblem_Message_IsCleaned_AndLaterLinesAreIndented()
        => AssertLines(ReportOf(problems: [new ToolProblem("SYG7", Hostile)]), $"SYG7: {ShownFirst}", ShownRest);

    [Theory]
    [InlineData("x\ny")]
    [InlineData("x\r\ny")]
    [InlineData("x\ny\n")]
    [InlineData("x\r\ny\r\n")]
    public void ToolProblem_Lines_AreSplitIndentedAndTheFinalEmptyPieceIsDropped(string message)
    {
        string text = MarkdownReport.Render(ReportOf(problems: [new ToolProblem("SYG7", message)]), "/repo");

        Assert.EndsWith("SYG7: x" + Environment.NewLine + "    y" + Environment.NewLine, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Finding_Message_IsCleaned_InEveryLocationShape()
    {
        FindingDetails subject = new(Subject: Hostile, FixSafety: null, FixCommand: null, FixSharedRef: null);

        AssertLines(ReportOf([FindingOf("src/A.cs", Hostile)]), $"- `src/A.cs`:3: {ShownFirst}", ShownRest);
        AssertLines(ReportOf([FindingOf(string.Empty, Hostile, ["App"])]), $"- `App` (project): {ShownFirst}", ShownRest);
        AssertLines(ReportOf([FindingOf(string.Empty, Hostile)]), $"- {ShownFirst}", ShownRest);
        AssertLines(ReportOf([FindingOf(string.Empty, Hostile, details: subject)]), $"- {ShownCode}:3: {ShownFirst}", ShownRest);
    }

    [Fact]
    public void Finding_ProjectNames_AreCleaned()
        => AssertLines(ReportOf([FindingOf(string.Empty, "m", [Hostile, "Other"])]), $"- {ShownCode}, `Other` (project): m");

    [Fact]
    public void Finding_FixCommand_IsCleaned()
    {
        AssertLines(
            ReportOf([FindingOf("src/A.cs", "m", details: new FindingDetails(Subject: null, FixSafety: "safe", FixCommand: Hostile, FixSharedRef: null))]),
            $"  fix (safe): {ShownCode}");
    }

    [Fact]
    public void RuleHeader_Title_IsCleaned()
    {
        RuleInfo rule = new(Id: "SYG0001", Title: Hostile, FullDescription: null, HelpUri: null, Why: null, Do: null, Not: null);

        AssertLines(ReportOf([FindingOf("src/A.cs", "m")], rules: [rule]), $"## `SYG0001`: {ShownEscaped}", "- `src/A.cs`:3: m");
    }

    [Fact]
    public void RuleFullDescription_IsSplitIntoIndentedLines()
    {
        RuleInfo rule = new(Id: "SYG0001", Title: "Title", FullDescription: Hostile, HelpUri: null, Why: null, Do: null, Not: null);

        AssertLines(ReportOf([FindingOf("src/A.cs", "m")], rules: [rule]), "## `SYG0001`: Title", ShownFirst, ShownRest, "- `src/A.cs`:3: m");
    }

    [Fact]
    public void RuleHeader_Id_IsCleaned()
    {
        Finding finding = new("SYG0001\nFORGED", "error", "m", "src/A.cs", StartLine: 3, StartColumn: 1, EndLine: 3, EndColumn: 5, Projects: [], TargetFrameworks: [], Details: null);

        AssertLines(ReportOf([finding]), "## `SYG0001?FORGED`: SYG0001?FORGED", "- `src/A.cs`:3: m");
    }

    [Fact]
    public void RuleHeader_HelpUri_IsCleaned()
    {
        RuleInfo rule = new(Id: "SYG0001", Title: "Title", FullDescription: null, HelpUri: new Uri("http://x/a\u001bFORGED\U0000202Ed"), Why: null, Do: null, Not: null);

        AssertLines(ReportOf([FindingOf("src/A.cs", "m")], rules: [rule]), "## `SYG0001`: Title", "`http://x/a?FORGED?d`", "- `src/A.cs`:3: m");
    }

    // Markup in every channel (#754): a token is a code span that holds the text exactly, free text is escaped, and
    // the rendered report has no link, HTML or emphasis.
    [Fact]
    public void Markup_InAFindingPathAndMessage_RendersAsText()
        => AssertInert(ReportOf([FindingOf(Markup, Markup)]), 1, $"- {MarkupCode}:3: {MarkupText}");

    [Fact]
    public void Markup_InAMultiLineFindingMessage_StartsNoBlock()
    {
        const string message = Markup + "\n# " + Markup + "\n- " + Markup + "\n1. " + Markup;

        AssertInert(
            ReportOf([FindingOf("src/A.cs", message)]),
            0,
            $"- `src/A.cs`:3: {MarkupText}",
            $"    \\# {MarkupText}",
            $"    \\- {MarkupText}",
            $"    1\\. {MarkupText}");
    }

    [Fact]
    public void Markup_InASubject_RendersAsText()
    {
        FindingDetails subject = new(Subject: Markup, FixSafety: null, FixCommand: null, FixSharedRef: null);

        AssertInert(ReportOf([FindingOf(string.Empty, "m", details: subject)]), 1, $"- {MarkupCode}:3: m");
    }

    [Fact]
    public void Markup_InAProjectName_RendersAsText()
        => AssertInert(ReportOf([FindingOf(string.Empty, Markup, [Markup, "Other"])]), 1, $"- {MarkupCode}, `Other` (project): {MarkupText}");

    [Fact]
    public void Markup_InAMessageWithoutALocation_RendersAsText()
        => AssertInert(ReportOf([FindingOf(string.Empty, Markup)]), 0, $"- {MarkupText}");

    [Fact]
    public void Markup_InAFixCommand_RendersAsText()
    {
        FindingDetails details = new(Subject: null, FixSafety: "safe", FixCommand: Markup, FixSharedRef: null);

        AssertInert(ReportOf([FindingOf("src/A.cs", "m", details: details)]), 1, "- `src/A.cs`:3: m", $"  fix (safe): {MarkupCode}");
    }

    [Fact]
    public void Markup_InARuleIdAndTitle_RendersAsText()
    {
        RuleInfo rule = new(Id: Markup, Title: Markup, FullDescription: null, HelpUri: null, Why: null, Do: null, Not: null);

        AssertInert(ReportOf([FindingOf("src/A.cs", "m", Markup)], rules: [rule]), 1, $"## {MarkupCode}: {MarkupText}", "- `src/A.cs`:3: m");
    }

    [Fact]
    public void Markup_InARuleIdWithoutRuleInfo_IsTheCodeSpanAndTheEscapedTitle()
        => AssertInert(ReportOf([FindingOf("src/A.cs", "m", Markup)]), 1, $"## {MarkupCode}: {MarkupText}", "- `src/A.cs`:3: m");

    [Fact]
    public void Markup_InAFullDescription_RendersAsTextAndStartsNoBlock()
    {
        RuleInfo rule = new(Id: "SYG0001", Title: "Title", FullDescription: Markup + "\n# " + Markup + "\n  2) " + Markup, HelpUri: null, Why: null, Do: null, Not: null);

        AssertInert(
            ReportOf([FindingOf("src/A.cs", "m")], rules: [rule]),
            0,
            "## `SYG0001`: Title",
            MarkupText,
            $"    \\# {MarkupText}",
            $"      2\\) {MarkupText}",
            "- `src/A.cs`:3: m");
    }

    [Fact]
    public void Markup_InAHelpUri_RendersAsText()
    {
        const string uri = "http://x/a`b[x](u)<b>c</b>*d*_e_|f";
        RuleInfo rule = new(Id: "SYG0001", Title: "Title", FullDescription: null, HelpUri: new Uri(uri), Why: null, Do: null, Not: null);
        string text = Render(ReportOf([FindingOf("src/A.cs", "m")], rules: [rule]));

        Assert.Contains("\n``" + uri + "``\n", text, StringComparison.Ordinal);
        string html = Markdown.ToHtml(text, _pipeline);
        AssertLacks(html, "<a", "<b>", "<em>");
        Assert.Contains("<code>http://x/a`b[x](u)&lt;b&gt;c&lt;/b&gt;*d*_e_|f</code>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Markup_InAnAdvisoryPathMessageAndDetail_RendersAsText()
    {
        CheckReport report = ReportOf(sections: new CheckReportSections(Settings: null, NotChecked: null, Advisory: [new AdvisorySignal("kind", Path: Markup, Line: 4, Message: Markup, Detail: Markup)]));

        AssertInert(report, 1, $"- kind {MarkupCode}:4: {MarkupText}", $"  {MarkupText}");
    }

    [Fact]
    public void Markup_InANotCheckedRuleIdAndReason_RendersAsText()
        => AssertInert(ReportOf(sections: new CheckReportSections(Settings: null, NotChecked: [new NotCheckedRule(Markup, Markup)], Advisory: null)), 1, $"- {MarkupCode}: {MarkupText}");

    [Fact]
    public void Markup_InASettingHeaderLine_RendersAsText()
    {
        CheckReport report = ReportOf(sections: new CheckReportSections(Settings: [new ReportSetting("k", "d", "v", Ceiling: null, HeaderLine: Markup)], NotChecked: null, Advisory: null));

        AssertInert(report, 0, $"- setting: {MarkupText} (sy11a-analyzers.json)");
    }

    [Fact]
    public void Markup_InTheAffectedSection_RendersAsText()
    {
        CheckReport report = AffectedReport(Markup);

        AssertInert(
            report,
            4,
            $"affected: 3 project(s) vs {MarkupCode} (0123456), 1 changed file",
            $"full: {MarkupCode} changed",
            $"- {MarkupCode} (changed)",
            $"- `q` (via {MarkupCode})",
            $"- `r` ({MarkupText})");
    }

    [Fact]
    public void Markup_InAFullReason_RendersAsText()
        => AssertInert(ReportOf(run: RunOf("full", fullReason: Markup)), 1, $"full: {MarkupCode} changed");

    [Fact]
    public void Markup_InAnOtherConfigurationRow_RendersAsText()
        => AssertInert(OtherConfigurationReport(Markup), 3, $"- {MarkupCode} ({MarkupCode}) {MarkupCode}");

    [Fact]
    public void Markup_InAToolProblemMessage_RendersAsText()
        => AssertInert(ReportOf(problems: [new ToolProblem("SYG7", Markup + "\n" + Markup)]), 0, $"SYG7: {MarkupText}", $"    {MarkupText}");

    [Fact]
    public void Markup_InAnOverflowPath_RendersAsText()
    {
        CheckReport report = ReportOf([FindingOf("src/A.cs", "m"), FindingOf(Markup, "m")]);

        AssertInert(Render(report, maxLocationsPerRule: 1), 1, "- `src/A.cs`:3: m", $"+1 more in {MarkupCode}");
    }

    [Fact]
    public void Markup_InASnippet_RendersAsText()
    {
        using TempDirectory repository = new();
        _ = repository.WriteFile("src/A.cs", "one\ntwo\n  " + Markup + "  \nfour\n");

        AssertInert(Render(ReportOf([FindingOf("src/A.cs", "m")]), repository.Path), 1, "- `src/A.cs`:3: m", $"    {MarkupCode}");
    }

    // Block structure (#754): text that would start a heading, a list, a thematic break, a code block, a table or a
    // hard line break renders with the same blocks as a plain "x" in its place.
    private static readonly string[] _blockTags = ["<h1", "<h2", "<h3", "<h4", "<h5", "<h6", "<ul", "<ol", "<li", "<hr", "<pre", "<table", "<br", "<blockquote", "<p>"];

    private static readonly string[] _foreignTags = ["<h1", "<h3", "<h4", "<h5", "<h6", "<ol", "<hr", "<pre", "<table", "<br", "<blockquote"];

    private static string BlockProfile(string html)
        => string.Join(", ", _blockTags.Select(tag => tag + "=" + CountOf(html, tag).ToString(System.Globalization.CultureInfo.InvariantCulture)));

    // The hostile report renders the blocks the benign one renders, and none of the blocks the report never writes.
    private static void AssertSameBlocks(CheckReport hostile, CheckReport benign, params string[] expected)
    {
        string text = Render(hostile);
        AssertContainsLines(text, expected);

        string html = Markdown.ToHtml(text, _pipeline);

        Assert.Equal(BlockProfile(Markdown.ToHtml(Render(benign), _pipeline)), BlockProfile(html));
        Assert.All(_foreignTags, tag => Assert.DoesNotContain(tag, html, StringComparison.Ordinal));
    }

    private static CheckReport AdvisoryWithDetail(string detail) =>
        ReportOf(sections: new CheckReportSections(Settings: null, NotChecked: null, Advisory: [new AdvisorySignal("kind", Path: "src/A.cs", Line: 4, Message: "m", Detail: detail)]));

    [Theory]
    [InlineData("# x", "\\# x")]
    [InlineData("- x", "\\- x")]
    [InlineData("1. x", "1\\. x")]
    [InlineData("    code", "code")]
    [InlineData("---", "\\---")]
    [InlineData("===", "\\===")]
    [InlineData(": x", "\\: x")]
    public void BlockStarter_InAnAdvisoryDetail_StartsNoBlock(string detail, string shown)
        => AssertSameBlocks(AdvisoryWithDetail(detail), AdvisoryWithDetail("x"), "- kind `src/A.cs`:4: m", "  " + shown);

    private static CheckReport RuleWithDescription(string description) =>
        ReportOf([FindingOf("src/A.cs", "m")], rules: [new RuleInfo(Id: "SYG0001", Title: "Title", FullDescription: description, HelpUri: null, Why: null, Do: null, Not: null)]);

    [Theory]
    [InlineData("# x", "\\# x")]
    [InlineData("    code", "code")]
    [InlineData("- x", "\\- x")]
    [InlineData("1. x", "1\\. x")]
    public void BlockStarter_AtTheStartOfAFullDescription_StartsNoBlock(string description, string shown)
        => AssertSameBlocks(RuleWithDescription(description), RuleWithDescription("x"), "## `SYG0001`: Title", shown, "- `src/A.cs`:3: m");

    [Theory]
    [InlineData("- x", "- \\- x")]
    [InlineData("1. x", "- 1\\. x")]
    [InlineData("--", "- \\--")]
    [InlineData("# x", "- \\# x")]
    [InlineData("    code", "- code")]
    public void BlockStarter_InAMessageOnlyFinding_StartsNoBlock(string message, string shown)
        => AssertSameBlocks(ReportOf([FindingOf(string.Empty, message)]), ReportOf([FindingOf(string.Empty, "x")]), shown);

    [Fact]
    public void Title_EndingInAHashRun_KeepsTheRunInTheHeading()
    {
        RuleInfo rule = new(Id: "SYG0001", Title: "Title ##", FullDescription: null, HelpUri: null, Why: null, Do: null, Not: null);
        RuleInfo benign = rule with { Title = "Title x" };

        AssertSameBlocks(ReportOf([FindingOf("src/A.cs", "m")], rules: [rule]), ReportOf([FindingOf("src/A.cs", "m")], rules: [benign]), "## `SYG0001`: Title \\##");
        Assert.Contains("<code>SYG0001</code>: Title ##</h2>", Markdown.ToHtml(Render(ReportOf([FindingOf("src/A.cs", "m")], rules: [rule])), _pipeline), StringComparison.Ordinal);
    }

    [Fact]
    public void Title_OfOnlyHashes_KeepsThemInTheHeading()
    {
        RuleInfo rule = new(Id: "SYG0001", Title: "###", FullDescription: null, HelpUri: null, Why: null, Do: null, Not: null);

        string html = Markdown.ToHtml(Render(ReportOf([FindingOf("src/A.cs", "m")], rules: [rule])), _pipeline);

        Assert.Contains("<code>SYG0001</code>: ###</h2>", html, StringComparison.Ordinal);
    }

    private static Finding FindingWithFix(string path, string message) =>
        FindingOf(path, message, details: new FindingDetails(Subject: null, FixSafety: "safe", FixCommand: "dotnet format", FixSharedRef: null));

    [Fact]
    public void Message_EndingInTwoSpaces_BreaksNoLineBeforeTheFixLine()
    {
        AssertSameBlocks(
            ReportOf([FindingWithFix("src/A.cs", "m  ")]),
            ReportOf([FindingWithFix("src/A.cs", "m")]),
            "- `src/A.cs`:3: m",
            "  fix (safe): `dotnet format`");
    }

    [Fact]
    public void MessageOnly_EndingInTwoSpaces_BreaksNoLineBeforeTheFixLine()
    {
        AssertSameBlocks(
            ReportOf([FindingWithFix(string.Empty, "m  ")]),
            ReportOf([FindingWithFix(string.Empty, "m")]),
            "- m",
            "  fix (safe): `dotnet format`");
    }

    // A blank line in the text, then a line with the four-space indent of a later line, would open an indented code
    // block (#754): the Markdown writers drop the blank line, so the text after it stays text.
    private static void AssertNoCodeBlock(CheckReport report, params string[] expected)
    {
        string text = Render(report);
        AssertContainsLines(text, expected);

        string html = Markdown.ToHtml(text, _pipeline);

        AssertLacks(html, "<pre");
        Assert.DoesNotContain("<code>", html.Replace("<code>src/A.cs</code>", string.Empty, StringComparison.Ordinal).Replace("<code>SYG0001</code>", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("bee", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a\n\n  bee", "      bee")]
    [InlineData("a\n\n    bee", "        bee")]
    [InlineData("a\n \n    bee", "        bee")]
    public void BlankLine_InAFullDescription_OpensNoCodeBlock(string description, string shownRest)
    {
        RuleInfo rule = new(Id: "SYG0001", Title: "Title", FullDescription: description, HelpUri: null, Why: null, Do: null, Not: null);

        AssertNoCodeBlock(ReportOf([FindingOf("src/A.cs", "m")], rules: [rule]), "## `SYG0001`: Title", "a", shownRest, "- `src/A.cs`:3: m");
    }

    [Theory]
    [InlineData("a\n\n  bee", "      bee")]
    [InlineData("a\n\n    bee", "        bee")]
    public void BlankLine_InAToolProblem_OpensNoCodeBlock(string message, string shownRest)
        => AssertNoCodeBlock(ReportOf(problems: [new ToolProblem("SYG7", message)]), "SYG7: a", shownRest);

    [Theory]
    [InlineData("a\n\n  bee", "      bee")]
    [InlineData("a\n\n    bee", "        bee")]
    public void BlankLine_InAFindingMessage_OpensNoCodeBlock(string message, string shownRest)
        => AssertNoCodeBlock(ReportOf([FindingOf("src/A.cs", message)]), "- `src/A.cs`:3: a", shownRest);

    [Theory]
    [InlineData("a\n\n  bee", "      bee")]
    [InlineData("a\n\n    bee", "        bee")]
    public void BlankLine_InAMessageOnlyFinding_OpensNoCodeBlock(string message, string shownRest)
        => AssertNoCodeBlock(ReportOf([FindingOf(string.Empty, message)]), "- a", shownRest);

    [Fact]
    public void BlankLines_BeforeAMessageOnlyFinding_AreDropped()
        => AssertNoCodeBlock(ReportOf([FindingOf(string.Empty, "\n\n    bee")]), "- bee");

    // A message-only finding whose message is empty after the escaping still ends its own line, with the text
    // "(empty)": the next finding is a line of its own.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\n")]
    [InlineData("  \n ")]
    public void EmptyMessage_OfAMessageOnlyFinding_StillEndsItsLine(string message)
    {
        string text = Render(ReportOf([FindingOf(string.Empty, message), FindingOf("src/A.cs", "m")]));

        Assert.Contains("\n- (empty)\n- `src/A.cs`:3: m\n", text, StringComparison.Ordinal);
        string html = Markdown.ToHtml(text, _pipeline);
        Assert.Equal(2, CountOf(html, "<li"));
        Assert.Contains("<li>(empty)</li>", html, StringComparison.Ordinal);
        Assert.Contains("<li><code>src/A.cs</code>:3: m</li>", html, StringComparison.Ordinal);
    }

    // A full description with no content writes nothing: no "(empty)" line between the heading and what follows (#793).
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\n")]
    [InlineData(" \r\n ")]
    public void BlankFullDescription_WritesNoLine(string? description)
    {
        RuleInfo rule = new("SYG0001", "Title", description, new Uri("https://example.test/help"), Why: null, Do: null, Not: null);

        string text = Render(ReportOf([FindingOf("src/A.cs", "m")], rules: [rule]));

        AssertContainsLines(text, ["## `SYG0001`: Title", "`https://example.test/help`"]);
        Assert.DoesNotContain("(empty)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FullDescription_WithContent_IsWrittenUnderTheHeading()
    {
        RuleInfo rule = new("SYG0001", "Title", "Full description text", new Uri("https://example.test/help"), Why: null, Do: null, Not: null);

        AssertContainsLines(Render(ReportOf([FindingOf("src/A.cs", "m")], rules: [rule])), ["## `SYG0001`: Title", "Full description text", "`https://example.test/help`"]);
    }

    private static CheckReport AdvisoriesWithFirstDetail(string? detail)
    {
        AdvisorySignal[] advisory = [new("kind", Path: "src/A.cs", Line: 4, Message: "m", Detail: detail), new("kind", Path: "src/A.cs", Line: 5, Message: "n", Detail: null)];

        return ReportOf(sections: new CheckReportSections(Settings: null, NotChecked: null, Advisory: advisory));
    }

    // An advisory detail with no content writes no line, so the list stays tight: no blank line, no paragraph in an item.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\n")]
    [InlineData(" \r\n ")]
    [InlineData("\t")]
    public void BlankAdvisoryDetail_WritesNoLine_AndKeepsTheListTight(string detail)
    {
        string text = Render(AdvisoriesWithFirstDetail(detail));

        AssertContainsLines(text, ["- kind `src/A.cs`:4: m", "- kind `src/A.cs`:5: n"]);

        string html = Markdown.ToHtml(text, _pipeline);

        Assert.Equal(2, CountOf(html, "<li"));
        Assert.DoesNotMatch("<li>\\s*<p>", html);
    }

    [Fact]
    public void AdvisoryDetail_WithContent_IsWrittenIndentedUnderItsItem()
        => AssertContainsLines(Render(AdvisoriesWithFirstDetail("72 of 50")), ["- kind `src/A.cs`:4: m", "  72 of 50", "- kind `src/A.cs`:5: n"]);

    // The same with a fix line after the message: the fix line stays a line of its own.
    [Fact]
    public void BlankMessage_OfAMessageOnlyFinding_KeepsTheFixLineOnItsOwnLine()
    {
        string text = Render(ReportOf([FindingWithFix(string.Empty, "  \n ")]));

        Assert.Contains("\n- (empty)\n  fix (safe): `dotnet format`\n", text, StringComparison.Ordinal);
    }

    // An empty list item directly under a paragraph is a setext underline: the paragraph above would become a heading
    // (#754). The message-only finding with no writable line therefore writes "(empty)", and the body stays a paragraph.
    [Theory]
    [InlineData("full", "", "Full description text")]
    [InlineData("full", "   ", "Full description text")]
    [InlineData("full", "\n\n", "Full description text")]
    [InlineData("full", "  \n ", "Full description text")]
    [InlineData("why", "", "Why: because")]
    [InlineData("why", "   ", "Why: because")]
    [InlineData("why", "\n\n", "Why: because")]
    [InlineData("why", "  \n ", "Why: because")]
    [InlineData("help", "", "`https://example.test/help`")]
    [InlineData("help", "   ", "`https://example.test/help`")]
    [InlineData("help", "\n\n", "`https://example.test/help`")]
    [InlineData("help", "  \n ", "`https://example.test/help`")]
    public void BlankMessage_OfAMessageOnlyFinding_UnderTheRuleBody_ForgesNoHeading(string body, string message, string bodyLine)
    {
        RuleInfo rule = body switch
        {
            "full" => new RuleInfo("SYG0001", "Title", "Full description text", HelpUri: null, Why: null, Do: null, Not: null),
            "why" => new RuleInfo("SYG0001", "Title", FullDescription: null, HelpUri: null, Why: "because", Do: null, Not: null),
            _ => new RuleInfo("SYG0001", "Title", FullDescription: null, new Uri("https://example.test/help"), Why: null, Do: null, Not: null),
        };

        string text = Render(ReportOf([FindingOf(string.Empty, message)], rules: [rule]));

        Assert.Contains("\n" + bodyLine + "\n- (empty)\n", "\n" + text, StringComparison.Ordinal);

        string html = Markdown.ToHtml(text, _pipeline);

        Assert.Equal(1, CountOf(html, "<h2"));
        AssertLacks(html, "<h1", "<h3");
        Assert.Contains("<li>(empty)</li>", html, StringComparison.Ordinal);
        Assert.Matches("</h2>\\s*<p>", html);
    }
}
