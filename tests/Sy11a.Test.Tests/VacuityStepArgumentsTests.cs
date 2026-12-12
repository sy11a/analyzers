using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class VacuityStepArgumentsTests
{
    private const string Dotnet = "/usr/share/dotnet/dotnet";
    private const string Tree = "/tmp/t/vacuity-1/tree";
    private const string Results = "/tmp/t/vacuity-1/tree/artifacts/sy11a-test/vacuity/001-Foo.Tests";
    private const string Target = "/tmp/t/vacuity-1/tree/src/Foo.Tests/bin/Foo.Tests.dll";

    private static TestRunRequest Request(string tier, IReadOnlyList<string>? classes, bool noCoverage)
    {
        Assert.True(TierLimits.TryGet(tier, out TestTierLimit limit));
        return new TestRunRequest(Dotnet, Target, Results, Tree, "Foo.Tests", limit, "Foo.Tests.trx", FilterMethods: [], classes, noCoverage);
    }

    [Fact]
    public void Plan_WithClassesAndNoCoverage_HasOneFilterClassPerClassAndNoCoverletArguments()
    {
        IReadOnlyList<string> arguments = TestProcessRunner.Plan(Request("medium", ["Ns.A", "Ns.B+Inner"], noCoverage: true)).Arguments;

        Assert.DoesNotContain("--coverlet", arguments, StringComparer.Ordinal);
        Assert.DoesNotContain("--coverlet-output-format", arguments, StringComparer.Ordinal);
        Assert.Equal<IEnumerable<string>>(
            ["--filter-class", "Ns.A", "--filter-class", "Ns.B+Inner"],
            arguments.Skip(arguments.Count - 4));
        Assert.Contains("--report-xunit-trx-filename", arguments, StringComparer.Ordinal);
    }

    [Fact]
    public void Plan_WithoutTheVacuityFields_KeepsTheCoverageArgumentsAndAddsNoClassFilter()
    {
        IReadOnlyList<string> arguments = TestProcessRunner.Plan(Request("medium", classes: null, noCoverage: false)).Arguments;

        Assert.Contains("--coverlet", arguments, StringComparer.Ordinal);
        Assert.DoesNotContain("--filter-class", arguments, StringComparer.Ordinal);
    }

    [Fact]
    public void Plan_SmallTierWithTheTreeAsRepositoryRoot_BindsTheTreeReadOnlyAndTheResultsWritable()
    {
        IReadOnlyList<string> arguments = TestProcessRunner.Plan(Request("small", ["Ns.A"], noCoverage: true)).Arguments;

        int tree = IndexOfPair(arguments, "--ro-bind", Tree);
        int results = IndexOfPair(arguments, "--bind", Results);
        Assert.True(tree >= 0);
        Assert.True(results > tree);
        Assert.Equal(1, arguments.Count(static a => a is "--bind"));
    }

    [Fact]
    public void BuildArguments_TurnOffSelfPolicyWarningsAsErrorsAndStyleInBuild_AndUseNoLogger()
    {
        string[] arguments = BaseTreeBuild.BuildArguments("/tmp/t/tree/src/Foo.Tests/Foo.Tests.csproj");

        Assert.Equal("build", arguments[0]);
        Assert.Contains("-p:Sy11aSelfPolicy=false", arguments, StringComparer.Ordinal);
        Assert.Contains("-p:TreatWarningsAsErrors=false", arguments, StringComparer.Ordinal);
        Assert.Contains("-p:EnforceCodeStyleInBuild=false", arguments, StringComparer.Ordinal);
        Assert.Contains("-p:UseMicrosoftTestingPlatformRunner=true", arguments, StringComparer.Ordinal);
        Assert.Contains("-nodeReuse:false", arguments, StringComparer.Ordinal);
        Assert.DoesNotContain(arguments, static a => a.StartsWith("-logger", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef01234567", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF01234567", false)]
    [InlineData("--upload-pack=x", false)]
    [InlineData("-0123456789abcdef0123456789abcdef0123456", false)]
    [InlineData("master", false)]
    [InlineData("0123456", false)]
    [InlineData("", false)]
    public void IsObjectName_AcceptsOnlyAFullLowerCaseHexName(string value, bool expected)
        => Assert.Equal(expected, BaseTree.IsObjectName(value));

    [Fact]
    public void TheVacuityBudget_DefaultsToTenMinutesAndTakesTheOption()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), CheckRunOptions.Default.VacuityBudget);
        Assert.Equal(TimeSpan.FromMinutes(3), (CheckRunOptions.Default with { VacuityTimeout = 3 }).VacuityBudget);
        Assert.False(CheckRunOptions.Default.Vacuity);
    }

    [Theory]
    [InlineData(true, null, false, "--vacuity needs --affected")]
    [InlineData(false, 5, true, "--vacuity-timeout needs --vacuity")]
    [InlineData(true, 0, true, "--vacuity-timeout must be a positive number of minutes")]
    [InlineData(true, -3, true, "--vacuity-timeout must be a positive number of minutes")]
    [InlineData(true, 1441, true, "--vacuity-timeout must be at most 1440 minutes")]
    [InlineData(true, int.MaxValue, true, "--vacuity-timeout must be at most 1440 minutes")]
    [InlineData(true, 1440, true, null)]
    [InlineData(true, 5, true, null)]
    [InlineData(true, null, true, null)]
    [InlineData(false, null, false, null)]
    public void VacuityUsageError_RefusesTheCombinationsThatMeanNothing(bool vacuity, int? timeout, bool affected, string? expected)
    {
        CheckRunOptions options = new(Tiers: null, NoBuild: false, Vacuity: vacuity, VacuityTimeout: timeout);

        Assert.Equal(expected, CliRoot.VacuityUsageError(options, affected));
    }

    [Fact]
    public async Task TheStep_WithoutVacuityInputs_AddsNothingAsync()
    {
        List<Sy11a.Gate.Finding> findings = [];
        List<Sy11a.Gate.ToolProblem> problems = [];

        string section = await VacuityStep.RunAsync(inputs: null, [], [], findings, problems, TestContext.Current.CancellationToken);

        Assert.Empty(section);
        Assert.Empty(findings);
        Assert.Empty(problems);
    }

    [Fact]
    public async Task TheStep_WithNoCandidateRow_ReportsThatAndStartsNoTreeAsync()
    {
        using TempDirectory root = new();
        ChangedLines lines = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal), NoRepositoryRoot.Value);
        TestChangeAnalysis changes = new([], new HashSet<string>(StringComparer.Ordinal), lines, []);
        VacuityInputs vacuity = new(
            root.Path,
            Dotnet,
            root.Combine("temp"),
            new ChangeSet("origin/master", "0123456789abcdef0123456789abcdef01234567", ["src/Lib/Calculator.cs"]),
            new ProjectGraph(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)),
            TimeSpan.FromMinutes(1));
        AffectedRunInputs inputs = new(changes, [], new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal))
        {
            Vacuity = vacuity,
        };
        List<Sy11a.Gate.Finding> findings = [];
        List<Sy11a.Gate.ToolProblem> problems = [];

        string section = await VacuityStep.RunAsync(inputs, [], [], findings, problems, TestContext.Current.CancellationToken);

        Assert.Contains("## Vacuity (base 0123456)", section, StringComparison.Ordinal);
        Assert.Contains("No new or changed test rows", section, StringComparison.Ordinal);
        Assert.Empty(findings);
        Assert.Empty(problems);
        Assert.False(Directory.Exists(root.Combine("temp")));
    }

    private static int IndexOfPair(IReadOnlyList<string> arguments, string first, string second)
    {
        for (int i = 0; i + 1 < arguments.Count; i++)
        {
            if (arguments[i] == first && arguments[i + 1] == second)
            {
                return i;
            }
        }

        return -1;
    }
}
