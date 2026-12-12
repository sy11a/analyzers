using System.Text.Json.Nodes;
using Sy11a.Lint.Tests;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// `sy11a-test check --affected --vacuity` end to end (#1120, R-103): the head's new and changed rows run against the
/// base commit's production code in a temporary worktree, each is judged by its own TRX result, and the worktree is
/// gone when the run ends. The base adds nothing the head's rows could pass on by accident: the production change makes
/// the plain sum checked, so a row that expects the overflow fails on the base and a row that adds two numbers does not.
/// </summary>
public sealed class VacuityEndToEndTests : IClassFixture<GateRepoFixture>
{
    private const string BaseCalculator = """
        namespace Probe;

        public static class Calculator
        {
            public static int Add(int left, int right) => left + right;
        }
        """;

    private const string HeadCalculator = """
        namespace Probe;

        public static class Calculator
        {
            public static int Add(int left, int right) => checked(left + right);

            public static int Negate(int value) => -value;
        }
        """;

    private const string BaseNetworkTests = """
        namespace Probe.SmallTests;

        public sealed class NetworkTests
        {
            [Fact]
            public void Add_sums_both_operands() => Assert.Equal(4, Calculator.Add(2, 2));
        }
        """;

    private const string BaseCalculatorTests = """
        namespace Probe.SmallTests;

        public sealed class CalculatorTests
        {
            [Fact]
            public void Add_zero_is_identity() => Assert.Equal(5, Calculator.Add(5, 0));
        }
        """;

    private const string HeadCalculatorTests = """
        namespace Probe.SmallTests;

        public sealed class CalculatorTests
        {
            [Fact]
            public void Add_with_zero_is_identity() => Assert.Equal(5, Calculator.Add(5, 0));

            [Fact]
            public void Add_overflow_throws() => Assert.Throws<OverflowException>(() => Calculator.Add(int.MaxValue, 1));

            [Fact]
            public void Add_two_and_three_is_five() => Assert.Equal(5, Calculator.Add(2, 3));

            [Fact]
            [Trait("Pins", "keeps the plain sum for small values")]
            public void Add_small_values_keep_the_plain_sum() => Assert.Equal(7, Calculator.Add(3, 4));
        }
        """;

    private const string NewTypeTests = """
        namespace Probe.SmallTests;

        public sealed class NewTypeTests
        {
            [Fact]
            public void Negate_flips_the_sign() => Assert.Equal(-3, Calculator.Negate(3));
        }
        """;

    private const string CalculatorTestsPath = "src/Lib.SmallTests/CalculatorTests.cs";
    private const string NewTypeTestsPath = "src/Lib.SmallTests/NewTypeTests.cs";

    private readonly GateRepoFixture _repo;

    public VacuityEndToEndTests(GateRepoFixture repo) => _repo = repo;

    // One change, five rows: the row that expects the overflow fails on the base (it shows the change: no finding), the
    // row that adds two numbers passes there too (SYT-VACUOUS, an error), the marked row passes there (SYT-PINNED, a
    // note), the row that needs the new Negate cannot compile against the base (SYT-VACUITY-UNRUN, a note; the other
    // files still run) and the renamed row has the same body (no finding at all).
    [Fact]
    public async Task Each_row_is_judged_by_its_own_result_on_the_base_commit_and_the_worktree_is_goneAsync()
    {
        await _repo.ResetAsync();
        _repo.RemoveProject("Lib.MediumTests");
        _repo.RemoveProject("Lib.LargeTests");
        _repo.Write(GateRepoFixture.SmallTest, BaseNetworkTests);
        _repo.Write(GateRepoFixture.LibSource, BaseCalculator);
        _repo.Write(CalculatorTestsPath, BaseCalculatorTests);
        await _repo.CommitBaselineAsync();

        _repo.Write(GateRepoFixture.LibSource, HeadCalculator);
        _repo.Write(CalculatorTestsPath, HeadCalculatorTests);
        _repo.Write(NewTypeTestsPath, NewTypeTests);
        await _repo.CommitChangeAsync();

        CheckRun run = await ToolHarness.RunAsync(_repo.Check(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["TMPDIR"] = _repo.TempDirectory },
            "--affected", "--base", "origin/master", "--vacuity"));

        Assert.True(run.ExitCode is 1, run.Describe());
        JsonNode vacuous = Assert.Single(run.Results("SYT-VACUOUS"));
        Assert.Equal("error", CheckRun.Level(vacuous));
        Assert.Contains("Add_two_and_three_is_five", CheckRun.Message(vacuous), StringComparison.Ordinal);
        JsonNode pinned = Assert.Single(run.Results("SYT-PINNED"));
        Assert.Equal("note", CheckRun.Level(pinned));
        Assert.Contains("Add_small_values_keep_the_plain_sum", CheckRun.Message(pinned), StringComparison.Ordinal);
        JsonNode unrun = Assert.Single(run.Results("SYT-VACUITY-UNRUN"));
        Assert.Equal("note", CheckRun.Level(unrun));
        Assert.Contains("Negate_flips_the_sign", CheckRun.Message(unrun), StringComparison.Ordinal);
        // The head's own test run lists every test it ran (the slowest-tests table), so the report as a whole names the
        // rows; the verdicts do not: the vacuity section and the findings leave out a row that fails on the base.
        string sarifMessages = string.Join(' ', run.LoadSarif()["runs"]![0]!["results"]!.AsArray().Select(static r => (string)r!["message"]!["text"]!));
        int sectionStart = run.Output.IndexOf("## Vacuity (base ", StringComparison.Ordinal);
        Assert.True(sectionStart >= 0, run.Describe());
        int sectionEnd = run.Output.IndexOf("\n## ", sectionStart + 1, StringComparison.Ordinal);
        string vacuitySection = sectionEnd < 0 ? run.Output[sectionStart..] : run.Output[sectionStart..sectionEnd];
        Assert.Contains("Add_two_and_three_is_five", vacuitySection, StringComparison.Ordinal);
        Assert.DoesNotContain("Add_overflow_throws", vacuitySection + sarifMessages, StringComparison.Ordinal);
        Assert.DoesNotContain("Add_with_zero_is_identity", vacuitySection + sarifMessages, StringComparison.Ordinal);
        Assert.Contains("## Vacuity (base ", run.Output, StringComparison.Ordinal);
        // The dotnet child processes keep their own scratch files in the temporary directory (MSBuild nodes, NuGet, the
        // runtime's diagnostic pipes); the gate's own temp root (sy11a-test-<id>, which holds the base worktree) must be gone.
        string[] leftBehind =
        [
            .. Directory.GetFileSystemEntries(_repo.TempDirectory)
                .Select(static e => Path.GetFileName(e))
                .Where(static name => name.StartsWith("sy11a-test-", StringComparison.Ordinal)),
        ];
        Assert.Empty(leftBehind);
        string worktrees = await Git.RunAsync(_repo.Root, "worktree", "list", "--porcelain");
        _ = Assert.Single(worktrees.Split('\n'), static line => line.StartsWith("worktree ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Vacuity_without_affected_is_a_usage_errorAsync()
    {
        await _repo.ResetAsync();

        CheckRun run = await ToolHarness.RunAsync(_repo.Check(environment: null, "--vacuity"));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("--vacuity needs --affected", run.Error, StringComparison.Ordinal);
    }
}
