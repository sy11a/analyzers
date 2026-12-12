using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Arch.Cli;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The clone pass (0004 R-040, R-040a, R-041, R-042, S-3, #710): SYA1201 findings, the Type 3 advisory rows and the <c>--full</c> list, on hand-built jscpd reports.
/// </summary>
public sealed class ClonePassTests
{
    private const string Table = "class T\n{\n    static readonly object[] _t =\n    [\n        new Row(\"a\", 1),\n        new Row(\"b\", 2),\n    ];\n}\n";

    private const string TableFragment = "[\n        new Row(\"a\", 1),\n        new Row(\"b\", 2),\n    ]";

    private const string Logic = "class L\n{\n    int M(int x)\n    {\n        return x + 1;\n    }\n}\n";

    // 13 logic tokens (`int M ( int x ) { return x + 1 ; }`: the clone holds the whole method, so the header still counts under #910): under the 50-token minimum of R-040a (#710).
    private const string LogicFragment = "int M(int x)\n    {\n        return x + 1;\n    }";

    private const string RuleRow = "new(Id: RuleId, Title: \"t\", FullDescription: null, HelpUri: null, Why: \"w\", Do: \"d\", Not: \"n\")";

    // #710: the statements of a method body, every token of them logic: 4 per `Run();`, 3 per `x++;`.
    private static string FortyNine { get; } = Statements(runs: 10, increments: 3);

    private static string Fifty { get; } = Statements(runs: 11, increments: 2);

    // #373, R-040a: two test classes with the same `[Theory]` table; jscpd's span (68 tokens, measured with the pinned jscpd) runs from
    // `[Theory]` to the end of the attributed method's `public`.
    private const string CasesToModifiers = "[Theory]\n    [InlineData(\"arch\", 0)]\n    [InlineData(\"arch\", 1)]\n    [InlineData(\"test\", 0)]\n    [InlineData(\"test\", 1)]\n    [InlineData(\"test\", 2)]\n    [InlineData(\"mutate\", 0)]\n    [InlineData(\"mutate\", 2)]\n    [InlineData(\"mutate\", 143)]\n    public";

    private const string AsyncCases = "class RunTests\n{\n    private int _seed;\n\n    " + CasesToModifiers + " async Task Given_x_Async(string tool, int toolExit)\n    {\n        await Task.Delay(tool.Length + toolExit + _seed);\n    }\n}\n";

    private const string VoidCases = "class ReasonTests\n{\n    " + CasesToModifiers + " void Given_y(string reasonClass, int expectedCount)\n    {\n        Assert.Equal(expectedCount, reasonClass.Length);\n    }\n}\n";

    // #910: the span of each `sy11a-git` rule that the local-ci arch step of PR #896 reported, from the const above the `RuleInfo` through the `CheckAsync` header; the text is the text of the rule files.
    // SplitCodeAndTextRule.cs:28-41
    private const string SplitCodeAndTextFragment = """
            private const string MoveMessage = "chore: move the text changes to their own pull request";

            public RuleInfo Info { get; } = new(
                Id: RuleId,
                Title: "code and text in one pull request",
                FullDescription: null,
                HelpUri: null,
                Why: "AGENTS.md: the operator reviews code pull requests and the session merges text pull requests itself, so code in a text pull request skips review",
                Do: "move the text changes to their own pull request",
                Not: "do not move a text file under a code path to pass");

            public RuleInputs Needs => RuleInputs.Diff;

            public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
        """;

    // AttributionRule.cs:13-26
    private const string AttributionFragment = """
            private const string PlaceholderTitle = "<type>: <subject>";

            public RuleInfo Info { get; } = new(
                Id: RuleId,
                Title: "AI attribution",
                FullDescription: null,
                HelpUri: null,
                Why: "the operator's rule, no AI attribution in any git artifact",
                Do: "delete the line",
                Not: "do not reword it into prose that names the tool");

            public RuleInputs Needs => RuleInputs.Commits;

            public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
        """;

    // BranchNameRule.cs:36-49
    private const string BranchNameFragment = """
            private const string FallbackSlug = "branch";

            public RuleInfo Info { get; } = new(
                Id: RuleId,
                Title: "branch name does not match the dialect",
                FullDescription: null,
                HelpUri: null,
                Why: "the corpus audit of 28 repositories and 1,849 pull requests (case 0010) read the branches of the fleet and found them in more than one shape, with no rule that held them to one",
                Do: "rename the branch to the form of the dialect: `type/slug` under `conventional`, `bl/NNN-slug` under `backlog`",
                Not: "do not rename a branch that is already pushed on your own: the ref is shared, and the fix is then the operator's");

            public RuleInputs Needs => RuleInputs.Branch;

            public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
        """;

    // SquashOnlyRule.cs:35-48
    private const string SquashOnlyFragment = """
            private static readonly string[] _fixupPrefixes = ["fixup!", "squash!", "amend!"];

            public RuleInfo Info { get; } = new(
                Id: RuleId,
                Title: "a merge or fixup commit in a squash-only repository",
                FullDescription: null,
                HelpUri: null,
                Why: "a squash-only repository keeps one commit per pull request: this repository's only merge commits are #1 to #3, from before squash-only, and a fixup! commit left in the range is a fold the writer meant to make",
                Do: "rebase the branch onto its base and fold fixup! commits with --autosquash",
                Not: "do not merge the base branch into the branch to update it");

            public RuleInputs Needs => RuleInputs.Commits;

            public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
        """;

    // OwnedFilesRule.cs:51-68
    private const string OwnedFilesFragment = """
            private static readonly string[] _configPaths =
            [
                GitSettings.ReleasePleaseConfigPath,
                GitSettings.ReleasePleaseRootConfigPath,
            ];

            public RuleInfo Info { get; } = new(
                Id: RuleId,
                Title: "a generated or owned file edited by hand",
                FullDescription: null,
                HelpUri: null,
                Why: "#40 reverted release 0.3.0 by hand in CHANGELOG.md, the manifest and two <Version> lines: a hand edit of what release-please writes diverges from what it computes, and the next release PR conflicts or writes a wrong version; the legislator's owned files are rewritten by its next upgrade",
                Do: "restore the file from the base in a new commit",
                Not: "do not edit it again by hand to match");

            public RuleInputs Needs => RuleInputs.Diff;

            public async Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Statements(int runs, int increments)
        => string.Join("\n        ", [.. Enumerable.Repeat("Run();", runs), .. Enumerable.Repeat("x++;", increments)]);

    private static string Body(string statements)
        => "class L\n{\n    int x;\n\n    void M()\n    {\n        " + statements + "\n    }\n\n    void Run()\n    {\n    }\n}\n";

    // The logic count the gate computes on `fragment`, so a boundary test states the count it relies on.
    private static int LogicTokens(string content, string fragment)
    {
        int start = content.IndexOf(fragment, StringComparison.Ordinal);
        SyntaxTree tree = CSharpSyntaxTree.ParseText(content, cancellationToken: Token);
        return DeclarationOnlySyntax.CountLogicTokens(tree, new TextSpan(start, fragment.Length), Token);
    }

    // A declaration-only table whose literals differ per copy, so each copy is its own fragment of a file that holds several.
    private static string TableNumbered(int n)
        => string.Create(CultureInfo.InvariantCulture, $"class T{n}\n{{\n    static readonly object[] _t =\n    {FragmentNumbered(n)};\n}}\n\n");

    private static string FragmentNumbered(int n)
        => string.Create(CultureInfo.InvariantCulture, $"[\n        new Row(\"a\", {n}),\n        new Row(\"b\", 2),\n    ]");

    private static ChangedLines WholeFiles(params string[] paths)
        => NoRepositoryRoot.WholeFiles(paths);

    private static ChangedLines Ranges(string path, int start, int end)
        => new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal) { [path] = new ChangedFileLines(WholeFile: false, [new ChangedLineRange(start, end)]) }, NoRepositoryRoot.Value);

    private static JscpdFileSide Side(string name, int start, int end) => new(name, start, end);

    private static JscpdClone Clone(string kind, JscpdFileSide first, JscpdFileSide second, bool? isNew = true, int tokens = 100, int lines = 20)
        => new(first, second, "csharp", kind, lines, tokens, isNew);

    private static JscpdReport Report(params JscpdClone[] clones) => new() { Duplicates = [.. clones] };

    private static int LineOf(string content, int index)
    {
        int line = 1;
        for (int i = 0; i < index; i++)
        {
            if (content[i] is '\n')
            {
                line++;
            }
        }

        return line;
    }

    private static JscpdLocation LocationOf(string content, int index)
    {
        int lineStart = index is 0 ? 0 : content.LastIndexOf('\n', index - 1, StringComparison.Ordinal) + 1;
        return new JscpdLocation(LineOf(content, index), index - lineStart);
    }

    // Writes the file and returns the side jscpd would report for `fragment`: 1-based lines, 0-based columns, end exclusive.
    private static JscpdFileSide Located(TempDirectory directory, string name, string content, string fragment)
    {
        _ = directory.WriteFile(name, content);
        int start = content.IndexOf(fragment, StringComparison.Ordinal);
        int end = start + fragment.Length;
        return new JscpdFileSide(name, LineOf(content, start), LineOf(content, end), LocationOf(content, start), LocationOf(content, end));
    }

    private static string[] Describe(IEnumerable<Finding> findings)
        => [.. findings.Select(static f => string.Create(CultureInfo.InvariantCulture, $"{f.RuleId} {f.Level} {f.Path}:{f.StartLine}-{f.EndLine} {f.Message}"))];

    [Fact]
    public void EmitFindings_ANewTypeOneCloneWithOneSideTouchingIsOneFindingOnThatSideNamingTheOther()
    {
        using TempDirectory directory = new();
        JscpdReport report = Report(Clone("exact", Side("src/Old.cs", 10, 30), Side("src/New.cs", 5, 25), tokens: 120));

        IReadOnlyList<Finding> findings = ClonePass.EmitFindings(report, WholeFiles("src/New.cs"), directory.Path, Token);

        Finding finding = Assert.Single(findings);
        Assert.Equal("SYA1201", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal("src/New.cs", finding.Path);
        Assert.Equal(5, finding.StartLine);
        Assert.Equal(25, finding.EndLine);
        Assert.Equal("duplicate of src/Old.cs:10-30 (120 tokens, Type 1); extract the shared code", finding.Message);
    }

    [Fact]
    public void EmitFindings_ARenamedCloneIsTypeTwoAndTheFindingSitsOnTheSecondSideWhenOnlyThatTouches()
    {
        using TempDirectory directory = new();
        JscpdReport report = Report(Clone("renamed", Side("src/A.cs", 1, 9), Side("src/B.cs", 3, 11), tokens: 75));

        IReadOnlyList<Finding> findings = ClonePass.EmitFindings(report, Ranges("src/B.cs", 5, 6), directory.Path, Token);

        Finding finding = Assert.Single(findings);
        Assert.Equal("src/B.cs", finding.Path);
        Assert.Equal("duplicate of src/A.cs:1-9 (75 tokens, Type 2); extract the shared code", finding.Message);
    }

    [Fact]
    public void EmitFindings_WhenOnlyTheFirstSideTouchesTheFindingSitsOnItAndNamesTheSecond()
    {
        using TempDirectory directory = new();
        JscpdReport report = Report(Clone("exact", Side("src/New.cs", 5, 25), Side("src/Old.cs", 10, 30)));

        IReadOnlyList<Finding> findings = ClonePass.EmitFindings(report, WholeFiles("src/New.cs"), directory.Path, Token);

        Assert.Equal(
            ["SYA1201 error src/New.cs:5-25 duplicate of src/Old.cs:10-30 (100 tokens, Type 1); extract the shared code"],
            Describe(findings));
    }

    [Fact]
    public void EmitFindings_ARangeThatDoesNotOverlapTheChangedLinesIsNotTouching()
    {
        using TempDirectory directory = new();
        JscpdReport report = Report(Clone("exact", Side("src/A.cs", 1, 10), Side("src/B.cs", 1, 10)));

        Assert.Empty(ClonePass.EmitFindings(report, Ranges("src/A.cs", 11, 20), directory.Path, Token));
        _ = Assert.Single(ClonePass.EmitFindings(report, Ranges("src/A.cs", 10, 20), directory.Path, Token));
    }

    [Fact]
    public void EmitFindings_WhenBothSidesTouchTheFindingSitsOnTheFirstFileAfterTheSort()
    {
        using TempDirectory directory = new();
        JscpdClone swapped = Clone("exact", Side("src/B.cs", 40, 60), Side("src/A.cs", 1, 20));
        ChangedLines changed = WholeFiles("src/A.cs", "src/B.cs");

        IReadOnlyList<Finding> findings = ClonePass.EmitFindings(Report(swapped), changed, directory.Path, Token);

        // One clone alone keeps jscpd's own orientation.
        Assert.Equal(["SYA1201 error src/B.cs:40-60 duplicate of src/A.cs:1-20 (100 tokens, Type 1); extract the shared code"], Describe(findings));
    }

    [Fact]
    public void EmitFindings_TheSamePairReportedBothWaysIsOneFindingOnTheSortedFirstSide()
    {
        using TempDirectory directory = new();
        JscpdClone ab = Clone("exact", Side("src/A.cs", 1, 20), Side("src/B.cs", 40, 60));
        JscpdClone ba = Clone("exact", Side("src/B.cs", 40, 60), Side("src/A.cs", 1, 20));
        ChangedLines changed = WholeFiles("src/A.cs", "src/B.cs");
        string[] expected = ["SYA1201 error src/A.cs:1-20 duplicate of src/B.cs:40-60 (100 tokens, Type 1); extract the shared code"];

        Assert.Equal(expected, Describe(ClonePass.EmitFindings(Report(ab, ba), changed, directory.Path, Token)));
        Assert.Equal(expected, Describe(ClonePass.EmitFindings(Report(ba, ab), changed, directory.Path, Token)));
    }

    [Fact]
    public void EmitFindings_TheOutputIsTheSameForEveryOrderOfTheInput()
    {
        using TempDirectory directory = new();
        JscpdClone[] clones =
        [
            Clone("exact", Side("src/C.cs", 1, 10), Side("src/Old.cs", 1, 10), tokens: 30),
            Clone("renamed", Side("src/A.cs", 5, 15), Side("src/Old.cs", 20, 30), tokens: 50),
            Clone("exact", Side("src/B.cs", 2, 12), Side("src/Old.cs", 40, 50), tokens: 70),
        ];
        ChangedLines changed = WholeFiles("src/A.cs", "src/B.cs", "src/C.cs");
        int[][] orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];

        string[][] results = [.. orders.Select(order => Describe(ClonePass.EmitFindings(Report([.. order.Select(i => clones[i])]), changed, directory.Path, Token)))];

        Assert.Equal(
            [
                "SYA1201 error src/A.cs:5-15 duplicate of src/Old.cs:20-30 (50 tokens, Type 2); extract the shared code",
                "SYA1201 error src/B.cs:2-12 duplicate of src/Old.cs:40-50 (70 tokens, Type 1); extract the shared code",
                "SYA1201 error src/C.cs:1-10 duplicate of src/Old.cs:1-10 (30 tokens, Type 1); extract the shared code",
            ],
            results[0]);
        Assert.All(results, result => Assert.Equal(results[0], result));
    }

    [Fact]
    public void EmitFindings_ACloneThatIsNotNewIsNoFinding()
    {
        using TempDirectory directory = new();
        ChangedLines changed = WholeFiles("src/A.cs", "src/B.cs");

        Assert.Empty(ClonePass.EmitFindings(Report(Clone("exact", Side("src/A.cs", 1, 9), Side("src/B.cs", 1, 9), isNew: false)), changed, directory.Path, Token));
        Assert.Empty(ClonePass.EmitFindings(Report(Clone("exact", Side("src/A.cs", 1, 9), Side("src/B.cs", 1, 9), isNew: null)), changed, directory.Path, Token));
    }

    [Theory]
    [InlineData("similar")]
    [InlineData("gap")]
    [InlineData("other")]
    public void EmitFindings_OnlyExactAndRenamedKindsAreFindings(string kind)
    {
        using TempDirectory directory = new();

        IReadOnlyList<Finding> findings = ClonePass.EmitFindings(Report(Clone(kind, Side("src/A.cs", 1, 9), Side("src/B.cs", 1, 9))), WholeFiles("src/A.cs", "src/B.cs"), directory.Path, Token);

        Assert.Empty(findings);
    }

    [Fact]
    public void EmitFindings_ACloneWithNeitherSideTouchingIsNoFinding()
    {
        using TempDirectory directory = new();

        IReadOnlyList<Finding> findings = ClonePass.EmitFindings(Report(Clone("exact", Side("src/A.cs", 1, 9), Side("src/B.cs", 1, 9))), WholeFiles("src/Other.cs"), directory.Path, Token);

        Assert.Empty(findings);
    }

    [Fact]
    public void EmitFindings_ACloneInsideOneFileIsAFinding()
    {
        using TempDirectory directory = new();
        JscpdReport report = Report(Clone("exact", Side("src/A.cs", 1, 10), Side("src/A.cs", 20, 30)));

        IReadOnlyList<Finding> onlyLater = ClonePass.EmitFindings(report, Ranges("src/A.cs", 20, 30), directory.Path, Token);
        IReadOnlyList<Finding> both = ClonePass.EmitFindings(report, WholeFiles("src/A.cs"), directory.Path, Token);

        Assert.Equal(["SYA1201 error src/A.cs:20-30 duplicate of src/A.cs:1-10 (100 tokens, Type 1); extract the shared code"], Describe(onlyLater));
        Assert.Equal(["SYA1201 error src/A.cs:1-10 duplicate of src/A.cs:20-30 (100 tokens, Type 1); extract the shared code"], Describe(both));
    }

    [Fact]
    public void EmitFindings_APathWithADotSlashPrefixIsReportedRepositoryRelative()
    {
        using TempDirectory directory = new();
        JscpdReport report = Report(Clone("exact", Side("./src/Old.cs", 1, 9), Side("./src/New.cs", 1, 9)));

        IReadOnlyList<Finding> findings = ClonePass.EmitFindings(report, WholeFiles("src/New.cs"), directory.Path, Token);

        Assert.Equal(["SYA1201 error src/New.cs:1-9 duplicate of src/Old.cs:1-9 (100 tokens, Type 1); extract the shared code"], Describe(findings));
    }

    [Fact]
    public void EmitFindings_ACloneSideWithoutALineRangeIsNoFinding()
    {
        using TempDirectory directory = new();
        ChangedLines changed = WholeFiles("src/A.cs", "src/B.cs");

        Assert.Empty(ClonePass.EmitFindings(Report(Clone("exact", new JscpdFileSide("src/A.cs"), Side("src/B.cs", 1, 9))), changed, directory.Path, Token));
        Assert.Empty(ClonePass.EmitFindings(Report(Clone("exact", Side("src/A.cs", 5, 4), Side("src/B.cs", 1, 9))), changed, directory.Path, Token));
        Assert.Empty(ClonePass.EmitFindings(Report(new JscpdClone(FirstFile: null, SecondFile: Side("src/B.cs", 1, 9), Format: "csharp", Kind: "exact", Lines: 5, Tokens: 50, IsNew: true)), changed, directory.Path, Token));
    }

    [Fact]
    public void EmitFindings_AReportWithoutDuplicatesIsEmpty()
    {
        using TempDirectory directory = new();

        Assert.Empty(ClonePass.EmitFindings(new JscpdReport(), WholeFiles("src/A.cs"), directory.Path, Token));
    }

    [Fact]
    public void EmitFindings_ADeclarationOnlyTouchingSideIsNoFindingButStaysInTheFullList()
    {
        using Repo repo = new();
        JscpdClone clone = Clone("exact", repo.TableSide("src/Old.cs"), repo.TableSide("src/New.cs"), tokens: 64);

        Assert.Empty(repo.Findings(clone, "src/New.cs"));
        CloneRow row = Assert.Single(repo.FullList(clone));
        Assert.Equal(64, row.Tokens);
        Assert.Equal("src/Old.cs", row.FirstRelative);
        Assert.Equal("src/New.cs", row.SecondRelative);
    }

    // #1102: a run of constants and a run of call-only switch arms are declaration-only, and a clone of either stays in the --full list.
    [Theory]
    [InlineData("    private const string A = \"a\";\n    private const string B = \"b\";\n    private const string C = \"c\";\n", "")]
    [InlineData("        \"quota\" => Commands.Quota(args[1..]),\n        \"usage\" => Commands.Usage(args[1..]),\n        _ => Fail(args),\n", "    private static string F(string x) => x switch\n    {\n")]
    public void EmitFindings_AConstRunOrACallOnlySwitchRunIsNoFindingButStaysInTheFullList(string fragment, string head)
    {
        using Repo repo = new();
        string content = "namespace App;\n\npublic static class C\n{\n" + head + fragment + (head.Length > 0 ? "    };\n" : string.Empty) + "}\n";
        JscpdClone clone = Clone("exact", repo.Side("src/Old.cs", content, fragment), repo.Side("src/New.cs", content, fragment), tokens: 64);

        Assert.Empty(repo.Findings(clone, "src/New.cs"));
        _ = Assert.Single(repo.FullList(clone));
    }

    [Fact]
    public void EmitFindings_OnlyTheTouchingSidesAreChecked_SoALogicOldSideDoesNotMakeAFinding()
    {
        using Repo repo = new();

        repo.AssertFindingsBothWays(0, repo.BodySide("src/Old.cs", Fifty), repo.TableSide("src/New.cs"), "src/New.cs");
    }

    [Fact]
    public void EmitFindings_AnUnreadableOldSideDoesNotMatterWhenItDoesNotTouch()
    {
        using Repo repo = new();
        JscpdFileSide gone = new("src/Gone.cs", 1, 9);

        Assert.Empty(repo.Findings(Clone("exact", gone, repo.TableSide("src/New.cs")), "src/New.cs"));
    }

    [Fact]
    public void EmitFindings_WhenBothSidesTouchAndOneHasFiftyLogicTokensTheCloneIsAFinding()
    {
        using Repo repo = new();

        repo.AssertFindingsBothWays(1, repo.BodySide("src/Logic.cs", Fifty), repo.TableSide("src/Table.cs"), "src/Logic.cs", "src/Table.cs");
    }

    [Fact]
    public void EmitFindings_WhenBothSidesTouchOneUnderFiftyAndOneAtFiftyLogicTokensTheCloneIsAFinding()
    {
        using Repo repo = new();
        Assert.Equal((49, 50), (BodyTokens(FortyNine), BodyTokens(Fifty)));


        repo.AssertFindingsBothWays(1, repo.BodySide("src/Under.cs", FortyNine), repo.BodySide("src/At.cs", Fifty), "src/Under.cs", "src/At.cs");
    }

    [Fact]
    public void EmitFindings_WhenBothSidesTouchAndBothAreUnderFiftyLogicTokensTheCloneIsNoFinding()
    {
        using Repo repo = new();
        JscpdClone clone = Clone("exact", repo.BodySide("src/One.cs", FortyNine), repo.BodySide("src/Two.cs", FortyNine));

        Assert.Empty(repo.Findings(clone, "src/One.cs", "src/Two.cs"));
    }

    [Fact]
    public void EmitFindings_WhenBothSidesTouchAndBothAreDeclarationOnlyTheCloneIsNoFinding()
    {
        using Repo repo = new();

        repo.AssertFindingsBothWays(0, repo.TableSide("src/One.cs"), repo.TableSide("src/Two.cs"), "src/One.cs", "src/Two.cs");
    }

    [Fact]
    public void EmitFindings_ALogicSideWithFiftyLogicTokensIsAFinding()
        => AssertBody(Fifty, logicTokens: 50, findings: 1);

    [Fact]
    public void EmitFindings_ALogicSideWithFortyNineLogicTokensIsNoFindingButStaysInTheFullList()
        => AssertBody(FortyNine, logicTokens: 49, findings: 0);

    [Fact]
    public void EmitFindings_AShortMethodUnderFiftyLogicTokensIsNoFinding()
        => AssertFragment(Logic, LogicFragment, logicTokens: 13, findings: 0);

    [Fact]
    public void EmitFindings_AnAttributeTableThatEndsWithTheMethodsModifiersIsNoFinding()
    {
        using Repo repo = new();
        JscpdClone clone = Clone("renamed", repo.Side("src/RunTests.cs", AsyncCases, CasesToModifiers), repo.Side("src/ReasonTests.cs", VoidCases, CasesToModifiers), tokens: 68);

        Assert.Empty(repo.Findings(clone, "src/RunTests.cs", "src/ReasonTests.cs"));
        _ = Assert.Single(repo.FullList(clone));
    }

    [Fact]
    public void EmitFindings_AnAttributeTableThatRunsIntoTheMethodsReturnTypeIsNoFinding()
    {
        // `void` is the return type, part of the method header (#910; it was the one logic token in #710): nothing is left.
        AssertFragment(VoidCases, CasesToModifiers + " void", logicTokens: 0, findings: 0);
    }

    [Fact]
    public void EmitFindings_AnAttributeTableThatRunsIntoAMethodWithFiftyLogicTokensIsAFinding()
    {
        string fragment = CasesToModifiers + " void Given_y()\n    {\n        " + Fifty;
        string content = "class ReasonTests\n{\n    int x;\n\n    " + fragment + "\n    }\n\n    void Run()\n    {\n    }\n}\n";

        // The `{` and the fifty tokens of the statements; the table, `public` and the header `void Given_y ( )` add nothing.
        AssertFragment(content, fragment, logicTokens: 51, findings: 1);
    }

    [Fact]
    public void EmitFindings_RuleInfoStyleRowsWithAConstantNameArgumentAreNoFinding()
    {
        const string Fragment = "[\n        " + RuleRow + ",\n        " + RuleRow + ",\n    ]";
        const string Content = "class Rules\n{\n    private const string RuleId = \"X\";\n\n    internal static IReadOnlyList<RuleInfo> All { get; } =\n    " + Fragment + ";\n}\n";

        // #910: a constant name is data, so `Id: RuleId` no longer makes the row logic (it did in #710, clarification 2026-10-24).
        AssertFragment(Content, Fragment, logicTokens: 0, findings: 0);
    }

    [Fact]
    public void EmitFindings_RuleInfoStyleRowsWithAnInvocationArgumentAreAFinding()
    {
        string row = RuleRow.Replace("Id: RuleId", "Id: Make(\"X\")", StringComparison.Ordinal);
        string fragment = "[\n        " + row + ",\n        " + row + ",\n    ]";
        string content = "class Rules\n{\n    internal static IReadOnlyList<RuleInfo> All { get; } =\n    " + fragment + ";\n}\n";

        // The invocation makes each row logic, so the whole collection counts.
        AssertFragment(content, fragment, logicTokens: 70, findings: 1);
    }

    [Fact]
    public void EmitFindings_TheSameRowsWithALiteralIdAreNoFinding()
    {
        string row = RuleRow.Replace("Id: RuleId", "Id: \"X\"", StringComparison.Ordinal);
        string fragment = "[\n        " + row + ",\n        " + row + ",\n    ]";
        string content = "class Rules\n{\n    internal static IReadOnlyList<RuleInfo> All { get; } =\n    " + fragment + ";\n}\n";

        AssertFragment(content, fragment, logicTokens: 0, findings: 0);
    }

    // #1334: two literal tables that are not copies of each other, the shapes of SuppressorAllowlist.cs:54 (one row per line) and
    // TestRepo.cs:28 (one line): tuple rows, or a string set that opens with `with(StringComparer.Ordinal)`.
    public static TheoryData<string> LiteralTableShapes { get; } = ["tuples", "with"];

    private const int LiteralRows = 25;

    private static string LiteralValue(string shape, int side, int row, bool invocation)
    {
        string number = (1500 + row).ToString(CultureInfo.InvariantCulture);
        string value = invocation ? "Make()" : "\"" + (side is 0 ? "CA" : "path") + number + "\"";
        if (shape is "with")
        {
            return value;
        }

        return side is 0 ? "(\"SYS" + number + "\", " + value + ")" : "(" + value + ", \"error\")";
    }

    // The side's file and the clone fragment in it; `invocation` makes the last row a call.
    private static (string Content, string Fragment) LiteralTable(string shape, int side, bool invocation)
    {
        IEnumerable<string> rows = Enumerable.Range(0, LiteralRows).Select(row => LiteralValue(shape, side, row, invocation && row is LiteralRows - 1));
        string[] elements = shape is "with" ? ["with(StringComparer.Ordinal)", .. rows] : [.. rows];
        string type = shape is "with" ? "HashSet<string>" : "(string Id, string Rule)[]";
        return side is 0
            ? ("namespace App;\n\ninternal static class Allowlist\n{\n    private static readonly " + type + " _entries =\n    ", "[\n        " + string.Join(",\n        ", elements) + ",\n    ]")
            : ("namespace App.Tests;\n\ninternal sealed class TestRepo\n{\n    internal readonly " + type + " Rules = ", "[" + string.Join(", ", elements) + "]");
    }

    // The clone of the two tables, src/New.cs changed: each fragment counts zero logic tokens or at least the minimum, the clone gives
    // `findings` SYA1201 findings, and the `--full` list keeps it either way.
    private static void AssertLiteralTables(string shape, bool invocation, int findings)
    {
        using Repo repo = new();
        JscpdFileSide[] sides = new JscpdFileSide[2];
        for (int side = 0; side < 2; side++)
        {
            (string head, string fragment) = LiteralTable(shape, side, invocation);
            string content = head + fragment + ";\n}\n";
            int logic = LogicTokens(content, fragment);
            Assert.True(invocation ? logic >= JscpdPolicy.MinTokens : logic is 0, string.Create(CultureInfo.InvariantCulture, $"{logic} logic tokens in: {fragment}"));
            sides[side] = repo.Side(side is 0 ? "src/Old.cs" : "src/New.cs", content, fragment);
        }

        JscpdClone clone = Clone("renamed", sides[0], sides[1]);
        Assert.Equal(findings, repo.Findings(clone, "src/New.cs").Count);
        _ = Assert.Single(repo.FullList(clone));
    }

    [Theory]
    [MemberData(nameof(LiteralTableShapes))]
    public void EmitFindings_TwoUnrelatedTupleOrWithTablesAreNoFindingButStayInTheFullList(string shape)
        => AssertLiteralTables(shape, invocation: false, findings: 0);

    [Theory]
    [MemberData(nameof(LiteralTableShapes))]
    public void EmitFindings_TheSameTablesWithAnInvocationRowAreAFinding(string shape)
        => AssertLiteralTables(shape, invocation: true, findings: 1);

    [Fact]
    public void EmitFindings_ASideWhoseFileHasASyntaxErrorFailsClosedToAFinding()
    {
        using Repo repo = new();
        const string Broken = Table + "\nclass Broken\n{\n    void M(\n}\n";

        // The table itself still counts 0: the parse error alone makes the finding.
        Assert.Equal(0, LogicTokens(Broken, TableFragment));
        _ = Assert.Single(repo.Findings(Clone("exact", repo.TableSide("src/Old.cs"), repo.Side("src/New.cs", Broken, TableFragment)), "src/New.cs"));
    }

    [Theory]
    [InlineData(Table + "\n#warning x\n", true)]
    [InlineData("#if NEVER\nclass Never\n{\n    void M() { Make(); }\n}\n#endif\n" + Table + "\n#if NEVER\nclass Never\n{\n    void M() { Make(); }\n}\n#endif\n", false)]
    public void EmitFindings_AParserWarningOrDisabledCodeOutsideTheSpanDoesNotFailClosed(string content, bool warned)
    {
        using Repo repo = new();

        // Only an Error diagnostic fails closed, and only disabled code inside the span does: the file has no error, a warning at most,
        // and the table still counts 0 (the inactive regions lie before and after it).
        Diagnostic[] diagnostics = [.. CSharpSyntaxTree.ParseText(content, cancellationToken: Token).GetDiagnostics(Token)];
        Assert.Equal(warned, diagnostics.Any(static d => d.Severity is DiagnosticSeverity.Warning));
        Assert.DoesNotContain(diagnostics, static d => d.Severity is DiagnosticSeverity.Error);
        Assert.Equal(0, LogicTokens(content, TableFragment));
        JscpdClone clone = Clone("exact", repo.TableSide("src/Old.cs"), repo.Side("src/New.cs", content, TableFragment), tokens: 64);

        Assert.Empty(repo.Findings(clone, "src/New.cs"));
        _ = Assert.Single(repo.FullList(clone));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 2)]
    public void EmitFindings_ASameFileCloneInAFileWithASyntaxErrorFailsClosedFromTheCachedNull(bool broken, int findings)
    {
        using Repo repo = new();
        string tables = string.Concat(Enumerable.Range(1, 3).Select(static n => TableNumbered(n)));
        string content = broken ? tables + "class Broken\n{\n    void M(\n}\n" : tables;

        // Two clones between tables of src/New.cs: the second one reads the null the first one cached. The same file without the error is quiet.
        JscpdClone first = Clone("exact", repo.Side("src/New.cs", content, FragmentNumbered(1)), repo.Side("src/New.cs", content, FragmentNumbered(2)));
        JscpdClone second = Clone("exact", repo.Side("src/New.cs", content, FragmentNumbered(1)), repo.Side("src/New.cs", content, FragmentNumbered(3)));

        Assert.Equal(findings, ClonePass.EmitFindings(Report(first, second), WholeFiles("src/New.cs"), repo.Root, Token).Count);
    }

    [Fact]
    public void EmitFindings_ACloneOverAnInactiveIfRegionFailsClosedToAFinding()
    {
        const string Fragment = "[\n        new Row(\"a\", 1),\n#if NEVER\n        new Row(Make(\"b\"), 2),\n#endif\n        new Row(\"c\", 3),\n    ]";
        const string Content = "class T\n{\n    static readonly object[] _t =\n    " + Fragment + ";\n}\n";

        // The active rows count 0; the inactive row is trivia, which the count cannot see.
        AssertFragment(Content, Fragment, logicTokens: 0, findings: 1);
    }

    [Fact]
    public void EmitFindings_ANonCSharpSideIsAFinding()
    {
        using Repo repo = new();

        _ = Assert.Single(repo.Findings(Clone("exact", repo.TableSide("src/Old.cs"), repo.TableSide("src/data.json")), "src/data.json"));
    }

    [Fact]
    public void EmitFindings_AMissingFileIsAFinding()
    {
        using Repo repo = new();
        JscpdFileSide missing = repo.TableSide("src/New.cs") with { Name = "src/Missing.cs" };

        _ = Assert.Single(repo.Findings(Clone("exact", repo.TableSide("src/Old.cs"), missing), "src/Missing.cs"));
    }

    [Fact]
    public void EmitFindings_AMissingStartOrEndLocationFailsClosedToAFinding()
    {
        using Repo repo = new();
        JscpdFileSide head = repo.TableSide("src/New.cs");

        repo.AssertEachHeadIsAFinding(
            head with { StartLoc = null },
            head with { EndLoc = null },
            head with { StartLoc = null, EndLoc = null },
            head with { StartLoc = head.StartLoc! with { Column = null } },
            head with { EndLoc = head.EndLoc! with { Line = null } });
    }

    [Fact]
    public void EmitFindings_ALocationOutsideTheFileFailsClosedToAFinding()
    {
        using Repo repo = new();
        JscpdFileSide head = repo.TableSide("src/New.cs");

        repo.AssertEachHeadIsAFinding(
            head with { EndLoc = new JscpdLocation(999, 0) },
            head with { EndLoc = new JscpdLocation(head.EndLoc!.Line, 9999) },
            head with { StartLoc = head.EndLoc, EndLoc = head.StartLoc },
            head with { StartLoc = new JscpdLocation(0, 0) });
    }

    public static TheoryData<string, string> GitRuleFragments { get; } = new()
    {
        { "SplitCodeAndTextRule", SplitCodeAndTextFragment },
        { "AttributionRule", AttributionFragment },
        { "BranchNameRule", BranchNameFragment },
        { "SquashOnlyRule", SquashOnlyFragment },
        { "OwnedFilesRule", OwnedFilesFragment },
    };

    public static TheoryData<string, string, string, string> GitRuleClones { get; } = new()
    {
        // The three hits of PR #896, jscpd's token count on each.
        { "SplitCodeAndTextRule", SplitCodeAndTextFragment, "AttributionRule", AttributionFragment },
        { "SplitCodeAndTextRule", SplitCodeAndTextFragment, "BranchNameRule", BranchNameFragment },
        { "SquashOnlyRule", SquashOnlyFragment, "OwnedFilesRule", OwnedFilesFragment },
    };

    private static string GitRuleHost(string name, string fragment)
        => "internal sealed class " + name + "\n{\n" + fragment + "\n    {\n        return default;\n    }\n}\n";

    [Theory]
    [MemberData(nameof(GitRuleFragments))]
    public void CountLogicTokens_ARuleInfoInitializerNeedsAndTheCheckAsyncHeaderAreUnderTheMinimum(string name, string fragment)
    {
        int logic = LogicTokens(GitRuleHost(name, fragment), fragment);

        // What is left is the const above the initializer and the like: a handful of tokens, under the 50 of R-040a.
        Assert.True(logic < JscpdPolicy.MinTokens, string.Create(CultureInfo.InvariantCulture, $"{logic} logic tokens in {name}"));
    }

    [Theory]
    [MemberData(nameof(GitRuleClones))]
    public void EmitFindings_TheRuleInfoNeedsAndCheckAsyncHeaderShapeOfTwoGitRulesIsNoFinding(string firstName, string firstFragment, string secondName, string secondFragment)
    {
        using Repo repo = new();
        JscpdClone clone = Clone("renamed", repo.Side("src/Old.cs", GitRuleHost(firstName, firstFragment), firstFragment), repo.Side("src/New.cs", GitRuleHost(secondName, secondFragment), secondFragment), tokens: 62);

        // Both sides touch the change and both are under the minimum.
        Assert.Empty(repo.Findings(clone, "src/Old.cs", "src/New.cs"));
        Assert.Empty(repo.Findings(clone, "src/New.cs"));
        _ = Assert.Single(repo.FullList(clone));
    }

    [Fact]
    public void EmitFindings_TheSameHeaderOverTwoDifferentBodiesOfFiftyLogicTokensIsAFinding()
    {
        string oldStatements = Statements(runs: 11, increments: 2);
        string newStatements = Statements(runs: 8, increments: 6);
        const string Header = "void M()\n    {\n        ";
        string oldFragment = Header + oldStatements + "\n    }";
        string newFragment = Header + newStatements + "\n    }";
        using Repo repo = new();

        // The fragment is the whole method (#910), so the header counts too: `void M ( )` is 4 tokens, the `{`, the 50 tokens of each body and the `}` are 52, 56 per side.
        Assert.Equal(56, LogicTokens(Body(oldStatements), oldFragment));
        Assert.Equal(56, LogicTokens(Body(newStatements), newFragment));
        JscpdClone clone = Clone("renamed", repo.Side("src/Old.cs", Body(oldStatements), oldFragment), repo.Side("src/New.cs", Body(newStatements), newFragment));
        _ = Assert.Single(repo.Findings(clone, "src/New.cs"));
    }

    // #910, the ruling conditions (a) to (d). Condition (c) is the three #896 shapes above.
    private static string Method(string header, string statements)
        => "class L\n{\n    int x;\n\n    " + header + "\n    {\n        " + statements + "\n    }\n\n    void Run()\n    {\n    }\n}\n";

    [Fact]
    public void EmitFindings_AnIdenticalBodyOfFiftyLogicTokensUnderDifferentHeadersIsAFinding()
    {
        string statements = Statements(runs: 11, increments: 2);
        string oldFragment = "void M()\n    {\n        " + statements + "\n    }";
        string newFragment = "int Other<T>(T a, string b) where T : class\n    {\n        " + statements + "\n    }";
        string oldContent = Method("void M()", statements);
        string newContent = Method("int Other<T>(T a, string b) where T : class", statements);
        using Repo repo = new();

        // (a) The clone holds each method whole (#910), so the headers count with the body (the braces and the 50 tokens of statements, 52): 4 and 16 tokens of header.
        Assert.Equal(56, LogicTokens(oldContent, oldFragment));
        Assert.Equal(68, LogicTokens(newContent, newFragment));
        JscpdClone clone = Clone("renamed", repo.Side("src/Old.cs", oldContent, oldFragment), repo.Side("src/New.cs", newContent, newFragment));
        _ = Assert.Single(repo.Findings(clone, "src/New.cs"));
        _ = Assert.Single(repo.Findings(clone, "src/Old.cs", "src/New.cs"));
    }

    // #910: a method copied whole under two names. The 10 statements and the braces are 42 tokens, under the minimum; the header, 12 tokens, brings the clone to 54.
    private const string OldCheckHeader = "public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)";

    private const string NewCheckHeader = "public Task<RuleOutcome> RunAsync(RunContext context, CancellationToken ct)";

    [Fact]
    public void EmitFindings_AWholeMethodCopiedUnderTwoNamesIsAFindingBecauseItsHeaderCounts()
    {
        string statements = Statements(runs: 10, increments: 0);
        string oldContent = Method(OldCheckHeader, statements);
        string newContent = Method(NewCheckHeader, statements);
        string oldFragment = OldCheckHeader + "\n    {\n        " + statements + "\n    }";
        string newFragment = NewCheckHeader + "\n    {\n        " + statements + "\n    }";
        using Repo repo = new();

        Assert.Equal(54, LogicTokens(oldContent, oldFragment));
        Assert.Equal(54, LogicTokens(newContent, newFragment));
        JscpdClone clone = Clone("renamed", repo.Side("src/Old.cs", oldContent, oldFragment), repo.Side("src/New.cs", newContent, newFragment));
        _ = Assert.Single(repo.Findings(clone, "src/New.cs"));
        _ = Assert.Single(repo.Findings(clone, "src/Old.cs", "src/New.cs"));
    }

    // #910, locations recorded from real jscpd 5.4.1 rather than built by a helper: two files, each holding one method of
    // ten `Run();` statements under the headers above, run from a scratch directory with
    // `jscpd --format csharp --ignore-identifiers --ignore-literals --reporters json --min-tokens 50 --absolute <dir>`.
    // jscpd reported one `renamed` clone of 55 tokens, A.cs 5:4 (position 30) to 17:5 (position 269) and B.cs 5:4 (position 35)
    // to 17:5 (position 272). Line 17 is `    }`, so column 5 is one past the closing brace: the end is exclusive.
    // Re-run with jscpd 5.4.1 and the gate's own arguments (`--baseline-from-ref HEAD`, gate-owned config, `--absolute`) over these two files
    // added to a repository: the same clone, `isNew: true`, the same locations. The gate drops a clone that is not new, so the fixture is new.
    [Fact]
    public void EmitFindings_TheLocationsRealJscpdReportsForAWholeMethodCoverItThroughTheClosingBraceAndAreAFinding()
    {
        string statements = Statements(runs: 10, increments: 0);
        string method = "{\n        " + statements + "\n    }";
        string oldContent = "class Alpha\n{\n    int a;\n\n    " + OldCheckHeader + "\n    " + method + "\n\n    string Tail() => \"alpha\";\n}\n";
        string newContent = "namespace Beta;\n\nclass Other\n{\n    " + NewCheckHeader + "\n    " + method + "\n}\n";
        using Repo repo = new();
        JscpdFileSide plainOld = repo.Side("src/A.cs", oldContent, OldCheckHeader + "\n    " + method);
        JscpdFileSide plainNew = repo.Side("src/B.cs", newContent, NewCheckHeader + "\n    " + method);
        JscpdFileSide recordedOld = plainOld with { Start = 5, End = 17, StartLoc = new JscpdLocation(5, 4), EndLoc = new JscpdLocation(17, 5) };
        JscpdFileSide recordedNew = plainNew with { Start = 5, End = 17, StartLoc = new JscpdLocation(5, 4), EndLoc = new JscpdLocation(17, 5) };

        // The recorded values map to jscpd's own `position` offsets, and the span ends after the closing brace.
        SourceText oldText = SourceText.From(oldContent);
        SourceText newText = SourceText.From(newContent);
        int oldStart = oldText.Lines[4].Start + 4;
        int oldEnd = oldText.Lines[16].Start + 5;
        int newEnd = newText.Lines[16].Start + 5;
        Assert.Equal(30, oldStart);
        Assert.Equal(269, oldEnd);
        Assert.Equal(272, newEnd);
        Assert.Equal('}', oldContent[oldEnd - 1]);
        Assert.Equal('}', newContent[newEnd - 1]);
        Assert.Equal(recordedOld.EndLoc, plainOld.EndLoc);
        Assert.Equal(recordedNew.EndLoc, plainNew.EndLoc);

        // Through the closing brace the header counts: 54 tokens, over the minimum.
        Assert.Equal(54, DeclarationOnlySyntax.CountLogicTokens(CSharpSyntaxTree.ParseText(oldContent, cancellationToken: Token), TextSpan.FromBounds(oldStart, oldEnd), Token));
        JscpdClone clone = Clone("renamed", recordedOld, recordedNew, tokens: 55, lines: 13);
        _ = Assert.Single(repo.Findings(clone, "src/B.cs"));
        _ = Assert.Single(repo.Findings(clone, "src/A.cs", "src/B.cs"));
    }

    [Fact]
    public void EmitFindings_AWholeMethodCopiedFromItsNameOnCountsTheNameAndTheParametersButNotTheReturnType()
    {
        string statements = Statements(runs: 10, increments: 0);
        const string OldTail = "CheckAsync(RunContext context, CancellationToken ct)";
        const string NewTail = "RunAsync(RunContext context, CancellationToken ct)";
        string oldContent = Method("public Task<RuleOutcome> " + OldTail, statements);
        string newContent = Method("public Task<RuleOutcome> " + NewTail, statements);
        string oldFragment = OldTail + "\n    {\n        " + statements + "\n    }";
        string newFragment = NewTail + "\n    {\n        " + statements + "\n    }";
        using Repo repo = new();

        // The span starts at the name: the 8 tokens of `CheckAsync ( ... )` and the 42 of the body are 50, the return type is outside.
        Assert.Equal(50, LogicTokens(oldContent, oldFragment));
        JscpdClone clone = Clone("renamed", repo.Side("src/Old.cs", oldContent, oldFragment), repo.Side("src/New.cs", newContent, newFragment));
        _ = Assert.Single(repo.Findings(clone, "src/New.cs"));

        // One statement fewer is 46 tokens: under the minimum.
        string shorter = Statements(runs: 9, increments: 0);
        string shortFragment = OldTail + "\n    {\n        " + shorter + "\n    }";
        Assert.Equal(46, LogicTokens(Method("public Task<RuleOutcome> " + OldTail, shorter), shortFragment));
    }

    [Fact]
    public void EmitFindings_TheSameBodyWithoutTheHeaderOrWithoutItsClosingBraceStaysUnderTheMinimum()
    {
        string statements = Statements(runs: 10, increments: 0);
        string oldContent = Method(OldCheckHeader, statements);
        string newContent = Method(NewCheckHeader, statements);
        string bodyOnly = "{\n        " + statements + "\n    }";
        string noClosingBrace = "{\n        " + statements;
        using Repo repo = new();

        // The body alone is 42 tokens.
        Assert.Equal(42, LogicTokens(oldContent, bodyOnly));
        JscpdClone body = Clone("exact", repo.Side("src/Old.cs", oldContent, bodyOnly), repo.Side("src/New.cs", newContent, bodyOnly));
        Assert.Empty(repo.Findings(body, "src/Old.cs", "src/New.cs"));

        // The header and the body without the closing brace do not hold the method: the header stays free, 41 tokens.
        string headerAndBody = OldCheckHeader + "\n    " + noClosingBrace;
        string newHeaderAndBody = NewCheckHeader + "\n    " + noClosingBrace;
        Assert.Equal(41, LogicTokens(oldContent, headerAndBody));
        JscpdClone cut = Clone("renamed", repo.Side("src/Old2.cs", oldContent, headerAndBody), repo.Side("src/New2.cs", newContent, newHeaderAndBody));
        Assert.Empty(repo.Findings(cut, "src/Old2.cs", "src/New2.cs"));
    }

    [Fact]
    public void EmitFindings_TheSameHeaderOverTwoDifferentBodiesIsNoFinding()
    {
        const string Header = "public async Task<RuleOutcome> CheckAsync<T>(RunContext context, T item, CancellationToken ct = default) where T : class";
        string oldContent = Method(Header, Statements(runs: 11, increments: 2));
        string newContent = Method(Header, Statements(runs: 4, increments: 9));
        using Repo repo = new();

        // (b) The clone is the header alone: the two bodies are not part of the span.
        Assert.Equal(0, LogicTokens(oldContent, Header));
        JscpdClone clone = Clone("exact", repo.Side("src/Old.cs", oldContent, Header), repo.Side("src/New.cs", newContent, Header));
        Assert.Empty(repo.Findings(clone, "src/Old.cs", "src/New.cs"));
        Assert.Empty(repo.Findings(clone, "src/New.cs"));
    }

    [Theory]
    [InlineData("src.P{0}")]
    [InlineData("_p{0}")]
    [InlineData("p{0}")]
    [InlineData("this.p{0}")]
    public void EmitFindings_AMappingInitializerOverLocalsFieldsOrASourceParameterIsAFinding(string valueFormat)
    {
        string assignments = string.Join(",\n            ", Enumerable.Range(1, 16).Select(i => "P" + i.ToString(CultureInfo.InvariantCulture) + " = " + string.Format(CultureInfo.InvariantCulture, valueFormat, i)));
        string fragment = "return new Dto\n        {\n            " + assignments + ",\n        };";
        string oldContent = Method("Dto Map(Src src)", fragment);
        string newContent = Method("Dto Copy(Src src)", fragment);
        using Repo repo = new();

        // (d) The mapping is logic: the right-hand sides read a local, a field or a source, none of them is a constant name.
        Assert.True(LogicTokens(oldContent, fragment) >= JscpdPolicy.MinTokens);
        JscpdClone clone = Clone("renamed", repo.Side("src/Old.cs", oldContent, fragment), repo.Side("src/New.cs", newContent, fragment));
        _ = Assert.Single(repo.Findings(clone, "src/New.cs"));
    }

    [Fact]
    public void EmitFindings_AMappingInitializerOverConstantNamesIsNoFinding()
    {
        string assignments = string.Join(",\n            ", Enumerable.Range(1, 16).Select(i => "P" + i.ToString(CultureInfo.InvariantCulture) + " = Defaults.P" + i.ToString(CultureInfo.InvariantCulture)));
        string fragment = "return new Dto\n        {\n            " + assignments + ",\n        };";

        // The counterpart of (d): the initializer is a table of constants, which is data. Only `return new Dto` and the `;` are left.
        AssertFragment(Method("Dto Map()", fragment), fragment, logicTokens: 4, findings: 0);
    }

    private static int BodyTokens(string statements) => LogicTokens(Body(statements), statements);

    // The same `fragment` of `content` in src/Old.cs and src/New.cs, src/New.cs changed: the fragment counts `logicTokens`, the
    // clone gives `findings` SYA1201 findings, and the `--full` list keeps it either way.
    private static void AssertFragment(string content, string fragment, int logicTokens, int findings)
    {
        Assert.Equal(logicTokens, LogicTokens(content, fragment));
        using Repo repo = new();
        JscpdClone clone = Clone("renamed", repo.Side("src/Old.cs", content, fragment), repo.Side("src/New.cs", content, fragment));
        Assert.Equal(findings, repo.Findings(clone, "src/New.cs").Count);
        _ = Assert.Single(repo.FullList(clone));
    }

    private static void AssertBody(string statements, int logicTokens, int findings) => AssertFragment(Body(statements), statements, logicTokens, findings);

    [Fact]
    public void EmitAdvisory_ListsOnlyTypeThreeClonesTouchingChangedLinesWithBothSides()
    {
        using TempDirectory directory = new();
        JscpdReport report = Report(
            Clone("similar", Side("src/Old.cs", 10, 30), Side("src/New.cs", 5, 25), isNew: false, tokens: 90, lines: 21),
            Clone("gap", Side("src/G1.cs", 1, 8), Side("src/New.cs", 40, 48), tokens: 40, lines: 9),
            Clone("similar", Side("src/Untouched.cs", 1, 9), Side("src/Old.cs", 1, 9)),
            Clone("exact", Side("src/Old.cs", 50, 60), Side("src/New.cs", 60, 70)),
            Clone("renamed", Side("src/Old.cs", 70, 80), Side("src/New.cs", 80, 90)));

        IReadOnlyList<CloneRow> rows = ClonePass.EmitAdvisory(report, WholeFiles("src/New.cs"), directory.Path);

        Assert.Equal(
            [
                new CloneRow("similar", 90, 21, "src/Old.cs", 10, 30, "src/New.cs", 5, 25),
                new CloneRow("gap", 40, 9, "src/G1.cs", 1, 8, "src/New.cs", 40, 48),
            ],
            rows);
    }

    [Fact]
    public void EmitAdvisory_APathIsReportedRepositoryRelative()
    {
        using TempDirectory directory = new();
        JscpdReport report = Report(Clone("similar", Side("./src/A.cs", 1, 9), Side(Path.Combine(directory.Path, "src", "B.cs"), 1, 9)));

        IReadOnlyList<CloneRow> rows = ClonePass.EmitAdvisory(report, WholeFiles("src/B.cs"), directory.Path);

        CloneRow row = Assert.Single(rows);
        Assert.Equal("src/A.cs", row.FirstRelative);
        Assert.Equal("src/B.cs", row.SecondRelative);
    }

    [Fact]
    public void CollectFullList_ListsEveryTypeOneAndTwoCloneRegardlessOfIsNewSortedByTokensDescending()
    {
        using TempDirectory directory = new();
        JscpdReport report = Report(
            Clone("exact", Side("src/A.cs", 1, 9), Side("src/B.cs", 1, 9), isNew: false, tokens: 100),
            Clone("renamed", Side("src/C.cs", 1, 9), Side("src/D.cs", 1, 9), isNew: true, tokens: 300),
            Clone("exact", Side("src/E.cs", 1, 9), Side("src/F.cs", 1, 9), isNew: null, tokens: 200),
            Clone("similar", Side("src/G.cs", 1, 9), Side("src/H.cs", 1, 9), tokens: 999),
            Clone("gap", Side("src/I.cs", 1, 9), Side("src/J.cs", 1, 9), tokens: 998));

        IReadOnlyList<CloneRow> rows = ClonePass.CollectFullList(report, directory.Path);

        Assert.Equal(
            [
                new CloneRow("renamed", 300, 20, "src/C.cs", 1, 9, "src/D.cs", 1, 9),
                new CloneRow("exact", 200, 20, "src/E.cs", 1, 9, "src/F.cs", 1, 9),
                new CloneRow("exact", 100, 20, "src/A.cs", 1, 9, "src/B.cs", 1, 9),
            ],
            rows);
    }

    [Fact]
    public void CollectFullList_EqualTokensAreOrderedByFirstPathThenStart()
    {
        using TempDirectory directory = new();
        JscpdReport report = Report(
            Clone("exact", Side("src/B.cs", 1, 9), Side("src/X.cs", 1, 9), tokens: 50),
            Clone("exact", Side("src/A.cs", 20, 29), Side("src/X.cs", 1, 9), tokens: 50),
            Clone("exact", Side("src/A.cs", 3, 12), Side("src/X.cs", 1, 9), tokens: 50));

        IReadOnlyList<CloneRow> rows = ClonePass.CollectFullList(report, directory.Path);

        Assert.Equal([("src/A.cs", 3), ("src/A.cs", 20), ("src/B.cs", 1)], rows.Select(static r => (r.FirstRelative, r.FirstStart)));
    }

    [Fact]
    public void CollectFullList_AReportWithoutDuplicatesIsEmpty()
    {
        using TempDirectory directory = new();

        Assert.Empty(ClonePass.CollectFullList(new JscpdReport(), directory.Path));
    }

    [Theory]
    [InlineData("exact", "Type 1")]
    [InlineData("renamed", "Type 2")]
    [InlineData("similar", "similar")]
    public void DisplayGateKind_MapsTheGateKindsAndLeavesTheRestAlone(string kind, string expected)
        => Assert.Equal(expected, ClonePass.DisplayGateKind(kind));

    // A temporary repository whose clone sides are located on real files, so each test names only its files, fragments and changes.
    private sealed class Repo : IDisposable
    {
        private readonly TempDirectory _directory = new();

        public string Root => _directory.Path;

        public JscpdFileSide Side(string name, string content, string fragment) => Located(_directory, name, content, fragment);

        public JscpdFileSide TableSide(string name) => Side(name, Table, TableFragment);

        public JscpdFileSide BodySide(string name, string statements) => Side(name, Body(statements), statements);

        public IReadOnlyList<Finding> Findings(JscpdClone clone, params string[] changed)
            => ClonePass.EmitFindings(Report(clone), WholeFiles(changed), _directory.Path, Token);

        public IReadOnlyList<CloneRow> FullList(JscpdClone clone) => ClonePass.CollectFullList(Report(clone), _directory.Path);

        // The clone in both of jscpd's orientations gives `expected` findings each time.
        public void AssertFindingsBothWays(int expected, JscpdFileSide first, JscpdFileSide second, params string[] changed)
        {
            Assert.Equal(expected, Findings(Clone("exact", first, second), changed).Count);
            Assert.Equal(expected, Findings(Clone("exact", second, first), changed).Count);
        }

        // Each broken src/New.cs side, cloned from a declaration-only src/Old.cs table, fails closed to one finding.
        public void AssertEachHeadIsAFinding(params JscpdFileSide[] heads)
        {
            JscpdFileSide old = TableSide("src/Old.cs");
            Assert.NotEmpty(heads);
            Assert.All(heads, head => Assert.Single(Findings(Clone("exact", old, head), "src/New.cs")));
        }

        public void Dispose() => _directory.Dispose();
    }
}
