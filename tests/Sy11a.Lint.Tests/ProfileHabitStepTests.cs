using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.Tests;

// Case 0006 R-044 (step 4 S4): the per-file habit on a real repository. master holds the base files; the work branch
// edits them in the working tree, and the change is the one profile mode computes. Every source puts statement N on
// line N + 4 (see Method).
public sealed class ProfileHabitStepTests : IAsyncLifetime
{
    private static readonly string[] _bracedIf = ["if (a)", "{", "    M();", "}"];

    // The change profile mode computes takes the untracked C# files in.
    private static readonly Func<string, bool> _isCSharp = static path => path.EndsWith(".cs", StringComparison.Ordinal);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-habit-").FullName;
    private readonly string _temp = Directory.CreateTempSubdirectory("sy11a-habit-temp-").FullName;

    public async ValueTask InitializeAsync()
    {
        await Git.InitAsync(_root);
        Write("App/Mostly.cs", Method([.. Var(9), .. Explicit(1)]));
        Write("App/Mixed.cs", Method([.. Var(6), .. Explicit(4)]));
        Write("App/Explicit.cs", Method([.. Explicit(9), .. Var(1)]));
        Write("App/Gone.cs", Method([.. Var(10)]));
        Write("App/Old.cs", Method([.. Var(10)]));
        // 600 000 chars of two UTF-8 bytes each: under one MiB as text, over it as bytes.
        Write("App/Wide.cs", Method([.. Var(9), .. Explicit(1)]) + "//" + new string('\u00e9', 600_000) + "\n");
        Write("App/Braced.cs", Method([.. Braced(5)]));
        Write("App/Omitted.cs", Method(OuterAndNested("x")));
        _ = await Git.RunAsync(_root, "add", "-A");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "base");
        _ = await Git.RunAsync(_root, "checkout", "-q", "-b", "work");
    }

    public ValueTask DisposeAsync()
    {
        foreach (string directory in new[] { _root, _temp })
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(directory, recursive: true);
        }

        return ValueTask.CompletedTask;
    }

    // The explicit-house mirror: the file is 90% `var` at the base, so an explicit type on a changed line warns, under
    // the family's first rule id, and the analyzer's IDE0008 on a changed `var` line leaves the report.
    [Fact]
    public async Task AFileAt90PercentVar_WarnsOnAChangedExplicitLine_AndDropsIde0008OnAChangedVarLineAsync()
    {
        Write("App/Mostly.cs", Method([Explicit(1, "z")[0], Var(1, "w")[0], .. Var(9)[2..], .. Explicit(1)]));
        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", _isCSharp, _temp, Token);

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, change, Token);

        ProfileFinding warning = Assert.Single(habits.Warnings);
        Assert.Equal(
            ("IDE0007", "warning", "consistency", "warn", "App/Mostly.cs", 5, 9, 5, 15),
            (warning.RuleId, warning.Level, warning.Kind, warning.Effect, warning.Path, warning.StartLine, warning.StartColumn, warning.EndLine, warning.EndColumn));
        Assert.Equal("var-vs-explicit: this file uses var at 90% of its sites at the base ref; this site uses explicit", warning.Message);

        ProfileReport report = Build([Finding("IDE0008", "App/Mostly.cs", 6), Finding("CA2100", "App/Mostly.cs", 5)], change, habits);

        Assert.Equal("CA2100", Assert.Single(report.Failing).RuleId);
        Assert.Equal([warning], report.Warnings);
    }

    // The plan's S4 fixture: 90% explicit at the base, a `var` house. A changed `var` line warns; a changed explicit line
    // does not.
    [Fact]
    public async Task AFileAt90PercentExplicit_WarnsOnAChangedVarLine_AndNotOnAChangedExplicitLineAsync()
    {
        Write("App/Explicit.cs", Method([Var(1, "w")[0], Explicit(1, "z")[0], .. Explicit(9)[2..], .. Var(1)]));

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, await GitChanges.GetWorkingTreeChangeAsync(_root, "master", _isCSharp, _temp, Token), Token);

        ProfileFinding warning = Assert.Single(habits.Warnings);
        Assert.Equal(("App/Explicit.cs", 5, 9, 12), (warning.Path, warning.StartLine, warning.StartColumn, warning.EndColumn));
        Assert.Equal("var-vs-explicit: this file uses explicit at 90% of its sites at the base ref; this site uses var", warning.Message);
        Assert.True(habits.Drops("IDE0007", "App/Explicit.cs", 5, 9, 5, 12));
        Assert.True(habits.Drops("IDE0007", "App/Explicit.cs", 6, 9, 6, 15));
        Assert.False(habits.Drops("IDE0007", "App/Explicit.cs", 9, 9, 9, 15));
    }

    // The review MAJOR: in a file at 90% explicit, `var x = Compute();` on a changed line is a site the counter does not
    // count (its initializer shows no type), so the habit has nothing to replace the analyzer's IDE0008 with and the
    // finding stays in the report. The counted `var w1 = "x";` on the next changed line is dropped under the habit's own
    // warning.
    [Fact]
    public async Task AnUncountedVarOnAChangedLine_KeepsItsIde0008_WhileACountedOneIsReplacedByTheHabitWarningAsync()
    {
        Write("App/Explicit.cs", Method(["var x = Compute();", Var(1, "w")[0], .. Explicit(9)[2..], .. Var(1)]));
        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", _isCSharp, _temp, Token);

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, change, Token);

        Assert.Equal(("App/Explicit.cs", 6), (Assert.Single(habits.Warnings).Path, habits.Warnings[0].StartLine));
        Assert.False(habits.Drops("IDE0008", "App/Explicit.cs", 5, 9, 5, 12));

        ProfileReport report = Build([Finding("IDE0008", "App/Explicit.cs", 5), Finding("IDE0008", "App/Explicit.cs", 6)], change, habits);

        Assert.Empty(report.Failing);
        Assert.Equal<(string, int)>(
            [("IDE0008", 5), ("IDE0008", 6)],
            report.Warnings!.Select(static w => (w.RuleId, w.StartLine)));
    }

    // The braces family counts the owning keyword (`if`, `else`). The spans below are the ones the analyzers report
    // (Roslynator 5.0.0, SDK IDE0011, read from a SARIF log): IDE0011 on the `if` keyword, RCS1004 on the whole if-else
    // statement, RCS1002 on the block alone. RCS1004 starts at its own counted `if`, so it drops; a block starts after
    // its owner's keyword, so an RCS1002 finding stays even on a counted site of a file whose habit is braces (the
    // current behaviour; see the S4 report).
    [Fact]
    public async Task BracesFindings_DropOnlyWhereTheirRealSpanStartsInACountedKeywordAsync()
    {
        Write("App/Braced.cs", Method([
            .. Braced(5),
            "if (b)", "{", "    M(b);", "}",
            "if (b) { M(b); }",
            "if (b)", "    M(b);",
            "if (b)", "{", "    M(b);", "}", "else", "{", "    M(!b);", "}",
            "M(b);",
        ]));

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, await GitChanges.GetWorkingTreeChangeAsync(_root, "master", _isCSharp, _temp, Token), Token);

        ProfileFinding warning = Assert.Single(habits.Warnings);
        Assert.Equal(("IDE0011", 30, 9, 30, 11), (warning.RuleId, warning.StartLine, warning.StartColumn, warning.EndLine, warning.EndColumn));
        Assert.True(habits.Drops("IDE0011", "App/Braced.cs", 30, 9, 30, 11));
        Assert.True(habits.Drops("RCS1004", "App/Braced.cs", 32, 9, 39, 10));
        Assert.False(habits.Drops("RCS1002", "App/Braced.cs", 26, 9, 28, 10));
        Assert.False(habits.Drops("RCS1002", "App/Braced.cs", 29, 16, 29, 25));
    }

    // The re-review MAJOR: a file whose braces habit is omitted (14 of 17 base sites). Only the nested
    // `foreach (var y in xs) M(y);` lines (19 and 27) change, so their `foreach` keywords are the only counted sites. The
    // outer if-else's RCS1004 (17:9-24:10) and the outer `while` block's RCS1002 (26:9-28:10) contain those sites but
    // start before them, so both stay in the report and the run has no habit warning.
    [Fact]
    public async Task OuterStatementFindings_AreNotDroppedByANestedChangedSiteAsync()
    {
        Write("App/Omitted.cs", Method(OuterAndNested("y")));
        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", _isCSharp, _temp, Token);

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, change, Token);

        Assert.Empty(habits.Warnings);
        Assert.True(habits.Drops("IDE0011", "App/Omitted.cs", 19, 13, 19, 20));
        Assert.False(habits.Drops("RCS1004", "App/Omitted.cs", 17, 9, 24, 10));
        Assert.False(habits.Drops("RCS1002", "App/Omitted.cs", 26, 9, 28, 10));

        ProfileReport report = Build(
            [FindingAt("RCS1004", "App/Omitted.cs", 17, 9, 24, 10), FindingAt("RCS1002", "App/Omitted.cs", 26, 9, 28, 10)], change, habits);

        Assert.Equal<(string, int)>(
            [("RCS1004", 17), ("RCS1002", 26)],
            report.Warnings!.Select(static w => (w.RuleId, w.StartLine)));
    }

    [Fact]
    public async Task AFileAt60Percent_GivesNothing_AndFollowsTheHouseAsync()
    {
        Write("App/Mixed.cs", Method([.. Explicit(1, "z"), .. Var(1, "w"), .. Var(6)[2..], .. Explicit(4)]));

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, await GitChanges.GetWorkingTreeChangeAsync(_root, "master", _isCSharp, _temp, Token), Token);

        Assert.Empty(habits.Warnings);
        Assert.False(habits.Drops("IDE0008", "App/Mixed.cs", 6, 9, 6, 12));
    }

    [Fact]
    public async Task ANewFile_GivesNothing_AndFollowsTheHouseAsync()
    {
        Write("App/New.cs", Method([.. Var(9), .. Explicit(1)]));

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, await GitChanges.GetWorkingTreeChangeAsync(_root, "master", _isCSharp, _temp, Token), Token);

        Assert.Empty(habits.Warnings);
        Assert.False(habits.Drops("IDE0008", "App/New.cs", 5, 9, 5, 12));
    }

    [Fact]
    public async Task ADeletedFile_IsSkippedAsync()
    {
        File.Delete(Path.Combine(_root, "App", "Gone.cs"));
        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", _isCSharp, _temp, Token);
        Assert.True(change.Lines.IsChanged("App/Gone.cs"));

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, change, Token);

        Assert.Empty(habits.Warnings);
        Assert.False(habits.Drops("IDE0008", "App/Gone.cs", 5, 9, 5, 12));
    }

    // A rename with an edit is judged against the base text under its old path.
    [Fact]
    public async Task ARenamedFile_IsJudgedAgainstItsOldPathAsync()
    {
        _ = await Git.RunAsync(_root, "mv", "App/Old.cs", "App/Renamed.cs");
        Write("App/Renamed.cs", Method([Explicit(1, "z")[0], .. Var(10)[1..]]));
        WorkingTreeChange change = await GitChanges.GetWorkingTreeChangeAsync(_root, "master", _isCSharp, _temp, Token);
        Assert.Equal("App/Old.cs", change.GetBasePath("App/Renamed.cs"));

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, change, Token);

        ProfileFinding warning = Assert.Single(habits.Warnings);
        Assert.Equal(("App/Renamed.cs", 5), (warning.Path, warning.StartLine));
        Assert.Contains("this file uses var at 100% of its sites", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEditedFileOverOneMebibyte_IsSkippedAsync()
    {
        Write("App/Mostly.cs", Method([Explicit(1, "z")[0], .. Var(9)[1..], .. Explicit(1)]) + "//" + new string('x', 1024 * 1024) + "\n");

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, await GitChanges.GetWorkingTreeChangeAsync(_root, "master", _isCSharp, _temp, Token), Token);

        Assert.Empty(habits.Warnings);
    }

    // #575 item 1: the size budget is in bytes. The base text is 600 000 chars (1.2 MB as UTF-8), so a char count would
    // judge it and warn on the explicit line.
    [Fact]
    public async Task ABaseTextOverOneMebibyteInBytes_IsSkipped_EvenWhenItIsUnderInCharsAsync()
    {
        Write("App/Wide.cs", Method([Explicit(1, "z")[0], .. Var(9)[1..], .. Explicit(1)]));

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, await GitChanges.GetWorkingTreeChangeAsync(_root, "master", _isCSharp, _temp, Token), Token);

        Assert.Empty(habits.Warnings);
    }

    [Fact]
    public async Task WarningsOfSeveralFiles_AreSortedByPathThenLineAsync()
    {
        Write("App/Mostly.cs", Method([Explicit(1, "z")[0], .. Var(9)[1..], Explicit(1, "q")[0]]));
        Write("App/Explicit.cs", Method([Var(1, "y")[0], .. Explicit(8)[1..], Var(1, "x")[0], .. Var(1)]));

        ProfileHabits habits = await ProfileHabitStep.JudgeAsync(_root, await GitChanges.GetWorkingTreeChangeAsync(_root, "master", _isCSharp, _temp, Token), Token);

        Assert.Equal<(string, int)>(
            [("App/Explicit.cs", 5), ("App/Explicit.cs", 13), ("App/Mostly.cs", 5), ("App/Mostly.cs", 14)],
            habits.Warnings.Select(static w => (w.Path, w.StartLine)));
    }

    private static ProfileReport Build(Finding[] findings, WorkingTreeChange change, ProfileHabits habits)
    {
        CheckReport report = new(CheckStatus.Findings, findings.Length, [], findings, [], []);
        return ProfileReportBuilder.Build(report, change, "/repo", "0.0.0", "2026-01-01T00:00:00Z", kinds: RuleKinds.Embedded, habits: habits);
    }

    private static Finding Finding(string rule, string path, int line)
        => new(rule, "error", "m", path, line, 9, line, 12, ["App"], ["net10.0"]);

    private static Finding FindingAt(string rule, string path, int startLine, int startColumn, int endLine, int endColumn)
        => new(rule, "error", "m", path, startLine, startColumn, endLine, endColumn, ["App"], ["net10.0"]);

    // Twelve omitted `if`s (lines 5 to 16), then a braced if-else (17 to 24) and a braced `while` (25 to 28), each holding
    // one omitted `foreach` over `variable` (lines 19 and 27), then `M(b);` (29).
    private static string[] OuterAndNested(string variable)
    {
        string nested = $"    foreach (var {variable} in xs) M({variable});";
        return
        [
            .. Enumerable.Repeat("if (a) M();", 12),
            "if (a)", "{", nested, "}", "else", "{", "    M(b);", "}",
            "while (a)", "{", nested, "}",
            "M(b);",
        ];
    }

    // `count` braced `if` statements, four lines each.
    private static string[] Braced(int count)
        => [.. Enumerable.Repeat(_bracedIf, count).SelectMany(static lines => lines)];

    private void Write(string relativePath, string content)
    {
        string full = Path.Combine(_root, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    // Statements on lines 5, 6, ...: "class C", "{", "    void M()", "    {" come first; each statement is indented by 8.
    private static string Method(string[] statements)
    {
        return "class C\n{\n    void M()\n    {\n"
            + string.Concat(statements.Select(static s => "        " + s + "\n"))
            + "    }\n}\n";
    }

    private static string[] Explicit(int count, string prefix = "e")
        => [.. Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"string {prefix}{i} = \"x\";"))];

    private static string[] Var(int count, string prefix = "v")
        => [.. Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"var {prefix}{i} = \"x\";"))];
}
