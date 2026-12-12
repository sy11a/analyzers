using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class TestRunOutcomeMapperTests
{
    private static readonly TestProject _project = new(
        "App.Tests",
        "/repo/src/App.Tests/App.Tests.csproj",
        "src/App.Tests/App.Tests.csproj",
        "/repo/src/App.Tests/bin/App.Tests.dll",
        new TestTierLimit(Tier: "small", Minutes: 1, MtpTimeout: "1m"));

    private readonly List<Finding> _findings = [];
    private readonly List<ToolProblem> _problems = [];

    private void Map(int exitCode, string output = "", bool hardKilled = false, params TrxTestResult[] trx)
    {
        TestRunOutcomeMapper.Map(
            _project,
            new TestRunResult(ExitCode: exitCode, HardKilled: hardKilled, Output: output),
            trx,
            retryRun: null,
            retryTrxResults: null,
            touchedTestKeys: null,
            _findings,
            _problems);
    }

    private void MapWithRetry(
        int exitCode,
        TrxTestResult[] trx,
        TestRunResult? retryRun,
        IReadOnlyList<TrxTestResult>? retryTrx,
        IReadOnlySet<string>? touched = null,
        bool hardKilled = false,
        string output = "")
    {
        TestRunOutcomeMapper.Map(
            _project,
            new TestRunResult(ExitCode: exitCode, HardKilled: hardKilled, Output: output),
            trx,
            retryRun,
            retryTrx,
            touched,
            _findings,
            _problems);
    }

    private static TestRunResult Retry(int exitCode, bool hardKilled = false)
        => new(ExitCode: exitCode, HardKilled: hardKilled, Output: string.Empty);

    private static TrxTestResult Result(string name, string outcome, string? message = null, string? key = null)
        => new(TestName: name, Outcome: outcome, Message: message, MethodKey: key);

    [Fact]
    public void Map_ReportsFlaky_AsErrorWhenTheTestIsTouched()
    {
        MapWithRetry(
            2,
            [Result("N.C.M", "Failed", "boom\nstack", "N.C.M")],
            Retry(0),
            [Result("N.C.M", "Passed")],
            new HashSet<string>(StringComparer.Ordinal) { "N.C.M" });

        Finding finding = Assert.Single(_findings);
        Assert.Equal("SYT-FLAKY", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal("N.C.M failed, then passed on the retry: boom", finding.Message);
        Assert.Empty(_problems);
    }

    [Fact]
    public void Map_ReportsFlaky_AsNoteWhenTheTestIsNotTouched()
    {
        MapWithRetry(
            2,
            [Result("N.C.M", "Failed", "boom", "N.C.M")],
            Retry(0),
            [Result("N.C.M", "Passed")],
            new HashSet<string>(StringComparer.Ordinal) { "N.C.Other" });

        Finding finding = Assert.Single(_findings);
        Assert.Equal("SYT-FLAKY", finding.RuleId);
        Assert.Equal("note", finding.Level);
    }

    [Fact]
    public void Map_ReportsFlaky_AsNoteInFullMode()
    {
        MapWithRetry(
            2,
            [Result("N.C.M", "Failed", "boom", "N.C.M")],
            Retry(0),
            [Result("N.C.M", "Passed")],
            touched: null);

        Finding finding = Assert.Single(_findings);
        Assert.Equal("SYT-FLAKY", finding.RuleId);
        Assert.Equal("note", finding.Level);
    }

    [Fact]
    public void Map_SplitsFlakyAndFail_WhenTheRetryExitsTwo()
    {
        MapWithRetry(
            2,
            [Result("T.A", "Failed", "a", "T.A"), Result("T.B", "Failed", "b", "T.B")],
            Retry(2),
            [Result("T.A", "Passed"), Result("T.B", "Failed", "b again")]);

        Assert.Equal(2, _findings.Count);
        Assert.Equal("SYT-FLAKY", _findings[0].RuleId);
        Assert.Equal("T.A failed, then passed on the retry: a", _findings[0].Message);
        Assert.Equal("SYT-FAIL", _findings[1].RuleId);
        Assert.Equal("T.B failed: b", _findings[1].Message);
        Assert.Empty(_problems);
    }

    public static TheoryData<string, int, bool, bool> NoRetryOutcomes
    {
        get
        {
            return new()
            {
                { "null retry", 0, false, false },
                { "hard killed", 0, true, true },
                { "exit 3", 3, false, true },
                { "exit 8", 8, false, true },
                { "exit 1", 1, false, true },
                { "null trx", 0, false, true },
                { "missing test", 0, false, true },
                { "failed again", 2, false, true },
                { "case differs", 0, false, true },
            };
        }
    }

    [Theory]
    [MemberData(nameof(NoRetryOutcomes))]
    public void Map_StaysFail_WhenTheRetryDoesNotShowThePass(string scenario, int retryExit, bool retryHardKilled, bool hasRetry)
    {
        TestRunResult? retryRun = hasRetry ? Retry(retryExit, retryHardKilled) : null;
        IReadOnlyList<TrxTestResult>? retryTrx = scenario switch
        {
            "null trx" => null,
            "missing test" => [Result("T.Other", "Passed")],
            "failed again" => [Result("T.A", "Failed", "again")],
            "case differs" => [Result("t.a", "Passed")],
            _ => [Result("T.A", "Passed")],
        };

        MapWithRetry(2, [Result("T.A", "Failed", "boom", "T.A")], retryRun, retryTrx);

        Finding finding = Assert.Single(_findings);
        Assert.Equal("SYT-FAIL", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal("T.A failed: boom", finding.Message);
        Assert.Empty(_problems);
    }

    [Fact]
    public void Map_MapsTheoryRowsIndependently_ByTheirOwnName()
    {
        MapWithRetry(
            2,
            [Result("N.C.M(x: 1)", "Failed", "one", "N.C.M"), Result("N.C.M(x: 2)", "Failed", "two", "N.C.M")],
            Retry(2),
            [Result("N.C.M(x: 1)", "Passed"), Result("N.C.M(x: 2)", "Failed", "two again")]);

        Assert.Equal(2, _findings.Count);
        Assert.Equal("SYT-FLAKY", _findings[0].RuleId);
        Assert.Equal("N.C.M(x: 1) failed, then passed on the retry: one", _findings[0].Message);
        Assert.Equal("SYT-FAIL", _findings[1].RuleId);
        Assert.Equal("N.C.M(x: 2) failed: two", _findings[1].Message);
    }

    [Theory]
    [InlineData(3, false, "SYT-TIMEOUT")]
    [InlineData(0, true, "SYT-TIMEOUT")]
    [InlineData(8, false, "SYT-NOTESTS")]
    public void Map_OtherBranchesDoNotChange_WithARetryPresent(int exitCode, bool hardKilled, string ruleId)
    {
        MapWithRetry(
            exitCode,
            [Result("T.A", "Failed", "boom", "T.A")],
            Retry(0),
            [Result("T.A", "Passed")],
            hardKilled: hardKilled);

        Finding finding = Assert.Single(_findings);
        Assert.Equal(ruleId, finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Empty(_problems);
    }

    [Theory]
    [InlineData("Ns.C.M", null, false)]
    [InlineData("Ns.C.M", "", false)]
    [InlineData(null, "", true)]
    [InlineData(null, "Ns.C.M", true)]
    [InlineData("Ns.C.M", "Ns.C.M", true)]
    [InlineData("Ns.DerivedTests.M", "Ns.BaseTests.M", true)]
    [InlineData("Ns.C.N", "Ns.C.M", false)]
    [InlineData("Ns.C.AM", "Ns.C.M", false)]
    public void IsTouched_DecidesByKeyThenMethodName(string? key, string? touchedKeys, bool expected)
    {
        // touchedKeys is a ';'-separated list; null is no set, "" is an empty set.
        IReadOnlySet<string>? touched = touchedKeys is null
            ? null
            : new HashSet<string>(touchedKeys.Split(';', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

        Assert.Equal(expected, TestRunOutcomeMapper.IsTouched(key, touched));
    }

    [Fact]
    public void Map_ReportsNothing_ForExitZero()
    {
        Map(0);

        Assert.Empty(_findings);
        Assert.Empty(_problems);
    }

    [Fact]
    public void Map_ReportsOneFailPerFailedTest_ForExitTwo()
    {
        Map(
            exitCode: 2,
            output: "output",
            hardKilled: false,
            Result("T.A", "Passed"),
            Result("T.B", "Failed", "boom\nstack"),
            Result("T.C", "Failed", "bang"));

        Assert.Empty(_problems);
        Assert.Equal(2, _findings.Count);
        Assert.All(_findings, f =>
        {
            Assert.Equal("SYT-FAIL", f.RuleId);
            Assert.Equal("error", f.Level);
            Assert.Equal("src/App.Tests/App.Tests.csproj", f.Path);
            Assert.Equal(["App.Tests"], f.Projects);
        });
        Assert.Equal("T.B failed: boom", _findings[0].Message);
        Assert.Equal("T.C failed: bang", _findings[1].Message);
    }

    [Fact]
    public void Map_ReportsProjectFailWithOutputTail_ForExitTwoWithoutFailedResults()
    {
        Map(exitCode: 2, output: "line one\nline two\n", hardKilled: false, Result("T.A", "Passed"));

        Finding finding = Assert.Single(_findings);
        Assert.Equal("SYT-FAIL", finding.RuleId);
        Assert.Contains("App.Tests failed", finding.Message, StringComparison.Ordinal);
        Assert.Contains("line two", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Map_ReportsNoTests_ForExitEight()
    {
        Map(8);

        Finding finding = Assert.Single(_findings);
        Assert.Equal("SYT-NOTESTS", finding.RuleId);
        Assert.Equal("zero tests ran in App.Tests", finding.Message);
    }

    [Fact]
    public void Map_ReportsTimeoutWithStillRunningNames_ForExitThree()
    {
        Map(3, "[slow] still running after 1m 00s: Tests.Sleep\n");

        Finding finding = Assert.Single(_findings);
        Assert.Equal("SYT-TIMEOUT", finding.RuleId);
        Assert.Equal("App.Tests exceeded the small limit of 1 min; still running: Tests.Sleep", finding.Message);
    }

    [Fact]
    public void Map_ReportsToolProblemNotTimeout_ForNativeRunnerArgumentAbort()
    {
        Map(3, "unknown option: --results-directory\nUsage: ...\n");

        Assert.Empty(_findings);
        ToolProblem problem = Assert.Single(_problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains("unknown option: --results-directory", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Map_KeepsTimeout_ForExitThreeWithStillRunningLinesEvenIfTheOutputSaysUnknownOption()
    {
        Map(3, "unknown option in a test name\n[slow] still running after 1m 00s: Tests.Sleep\n");

        Assert.Equal("SYT-TIMEOUT", Assert.Single(_findings).RuleId);
        Assert.Empty(_problems);
    }

    [Fact]
    public void Map_HardKilledWinsOverAnyExitCode()
    {
        Map(0, "still running after 1m 00s: Tests.Hang", hardKilled: true);

        Finding finding = Assert.Single(_findings);
        Assert.Equal("SYT-TIMEOUT", finding.RuleId);
        Assert.Contains("Tests.Hang", finding.Message, StringComparison.Ordinal);
        Assert.Empty(_problems);
    }

    [Fact]
    public void Map_KeepsTheoryNamesWithColonSpaceWhole()
    {
        Map(3, "[slow] still running after 1m 00s: Tests.Theory(a: 1, b: 2)\n");

        Assert.EndsWith("still running: Tests.Theory(a: 1, b: 2)", Assert.Single(_findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Map_RemovesDuplicateNamesInFirstSeenOrder()
    {
        Map(3, "still running after 1m: B\nstill running after 1m: A\r\nstill running after 1m 01s: B\n");

        Assert.EndsWith("still running: B; A", Assert.Single(_findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Map_NamesUnknown_WhenNoStillRunningLine()
    {
        Map(3, "nothing useful");

        Assert.EndsWith("still running: unknown", Assert.Single(_findings).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(139)]
    public void Map_ReportsToolProblem_ForOtherExitCodes(int exitCode)
    {
        Map(exitCode, "crash output");

        Assert.Empty(_findings);
        ToolProblem problem = Assert.Single(_problems);
        Assert.Equal("SYT-RUN", problem.Id);
        Assert.Contains(exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture), problem.Message, StringComparison.Ordinal);
        Assert.Contains("crash output", problem.Message, StringComparison.Ordinal);
    }
}
