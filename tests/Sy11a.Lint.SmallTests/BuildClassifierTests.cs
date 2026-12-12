using System.Globalization;
using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

public sealed class BuildClassifierTests
{
    private static readonly IReadOnlySet<string> _noKnownRules = new HashSet<string>(StringComparer.Ordinal);

    private static readonly CompiledProject[] _oneProject = [new("App", "net10.0", "App.sarif")];

    private static BuildEvidence Record(params BuildEvidenceDiagnostic[] diagnostics) =>
        EvidenceBuilder.Record([], diagnostics, succeeded: false);

    private static BuildEvidenceDiagnostic Error(string code, string file = "/src/App.csproj", int line = 0, int column = 0, string message = "m") =>
        EvidenceBuilder.Diagnostic("error", code, file, line, column, projectPath: null, targetFramework: string.Empty, taskName: string.Empty, message);

    private static IReadOnlyList<ToolProblem> Classify(BuildEvidence? evidence, int exitCode = 1, IReadOnlySet<string>? known = null, string output = "") =>
        BuildClassifier.Classify(evidence, exitCode, _oneProject, known ?? _noKnownRules, output);

    [Fact]
    public void UnknownErrorCode_IsReportedAsFileLineColumnErrorCodeMessage()
    {
        ToolProblem problem = Assert.Single(Classify(Record(
            Error("NU1101", "/src/App.csproj", 10, 3, "Unable to find package Foo"))));

        Assert.Equal("SY-BUILD", problem.Id);
        Assert.Equal("/src/App.csproj(10,3): error NU1101: Unable to find package Foo", problem.Message);
    }

    [Fact]
    public void ErrorWithoutAPosition_IsReportedWithTheFileOnly()
    {
        ToolProblem problem = Assert.Single(Classify(Record(Error("NU1101", "/src/App.csproj", message: "missing"))));

        Assert.Equal("/src/App.csproj: error NU1101: missing", problem.Message);
    }

    [Fact]
    public void KnownErrorCode_IsSkipped()
    {
        HashSet<string> known = [with(StringComparer.Ordinal), "CS0103"];

        IReadOnlyList<ToolProblem> problems = Classify(Record(Error("CS0103", "A.cs", 3, 5, "The name 'x' does not exist")), known: known);

        Assert.Empty(problems);
    }

    [Fact]
    public void KnownCodeNextToAnUnknownOne_OnlyTheUnknownOneIsReported()
    {
        HashSet<string> known = [with(StringComparer.Ordinal), "CS0103"];

        ToolProblem problem = Assert.Single(Classify(
            Record(Error("CS0103", "A.cs", 3, 5), Error("NU1101", message: "missing")),
            known: known));

        Assert.Contains("NU1101", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateCodes_AreReportedOnceWithTheFirstText()
    {
        ToolProblem problem = Assert.Single(Classify(Record(
            Error("NU1101", "/a/a.csproj", 1, 1, "first"),
            Error("NU1101", "/b/b.csproj", 2, 2, "second"))));

        Assert.Equal("/a/a.csproj(1,1): error NU1101: first", problem.Message);
    }

    [Fact]
    public void DifferentCodes_AreReportedEach()
    {
        IReadOnlyList<ToolProblem> problems = Classify(Record(Error("NU1101"), Error("MSB4057")));

        Assert.Equal(2, problems.Count);
    }

    [Fact]
    public void CodelessErrors_AreDeduplicatedByTheirText()
    {
        IReadOnlyList<ToolProblem> problems = Classify(Record(
            Error(string.Empty, "/src/App.csproj", 10, 3, "codeless failure"),
            Error(string.Empty, "/src/App.csproj", 10, 3, "codeless failure"),
            Error(string.Empty, "/src/App.csproj", 10, 3, "another failure")));

        Assert.Equal(
            ["/src/App.csproj(10,3): error: codeless failure", "/src/App.csproj(10,3): error: another failure"],
            [.. problems.Select(p => p.Message)]);
        Assert.All(problems, p => Assert.Equal("SY-BUILD", p.Id));
    }

    [Theory]
    [InlineData("X-1")]
    [InlineData("SY-NOPACKVERSION")]
    [InlineData("SY-SDK")]
    [InlineData("MSB4057")]
    public void ErrorWhoseCodeIsNotARuleInTheLog_IsReportedWithItsCode(string code)
    {
        ToolProblem problem = Assert.Single(Classify(Record(Error(code))));

        Assert.Contains("error " + code + ": ", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WarningsAreNotErrors()
    {
        BuildEvidence record = Record(EvidenceBuilder.Diagnostic("warning", "CS0168", "A.cs", 1, 1, projectPath: null, targetFramework: string.Empty, taskName: string.Empty));

        ToolProblem problem = Assert.Single(Classify(record, output: "A.cs(1,1): warning CS0168: unused"));

        // A non-zero exit with no error diagnostic is the output-tail problem, not a warning's text.
        Assert.Equal("A.cs(1,1): warning CS0168: unused", problem.Message);
    }

    [Fact]
    public void NonZeroExitWithoutAnyErrorDiagnostic_ReportsTheOutputTail()
    {
        string output = string.Join('\n', Enumerable.Range(1, 30).Select(i => string.Create(CultureInfo.InvariantCulture, $"line {i}")));

        ToolProblem problem = Assert.Single(Classify(Record(), output: output));

        Assert.Equal("SY-BUILD", problem.Id);
        Assert.EndsWith("line 30", problem.Message, StringComparison.Ordinal);
        Assert.Contains("line 11", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("line 10" + Environment.NewLine, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NonZeroExitWhoseOnlyErrorIsKnown_HasNoTailProblem()
    {
        HashSet<string> known = [with(StringComparer.Ordinal), "CS0103"];

        IReadOnlyList<ToolProblem> problems = Classify(Record(Error("CS0103", "A.cs", 1, 1)), known: known, output: "Build FAILED.");

        Assert.Empty(problems);
    }

    [Fact]
    public void ZeroExitWithoutErrors_HasNoProblems() =>
        Assert.Empty(Classify(EvidenceBuilder.Record([]), exitCode: 0, output: "Build succeeded."));

    [Fact]
    public void NoRecord_HasNoClassification() =>
        Assert.Empty(Classify(evidence: null, output: "error NU1101: would have been reported from stdout"));

    [Theory]
    [InlineData("""{"ruleId":"CA9999","level":"note"}""")]
    [InlineData("""{"ruleId":"CA9999","level":"none"}""")]
    [InlineData("""{"ruleId":"CA9999","level":"error","suppressions":[{"kind":"inSource"}]}""")]
    [InlineData("""{"ruleId":"CA9999","level":"warning","suppressions":[{"kind":"external"}]}""")]
    public void KnownCodeThatIsNotAFinding_IsStillABuildProblem(string result)
    {
        string directory = Directory.CreateTempSubdirectory("sy11a-collector-").FullName;
        try
        {
            string sarifPath = Path.Combine(directory, "App.sarif");
            File.WriteAllText(sarifPath, $$"""{"version":"2.1.0","runs":[{"results":[{{result}}]}]}""");
            CompiledProject[] projects = [new("App", "net10.0", sarifPath)];

            HashSet<string> known = SarifRuleCollector.CollectRuleIds(projects);
            ToolProblem problem = Assert.Single(BuildClassifier.Classify(Record(Error("CA9999", message: "injected by a target")), 1, projects, known, string.Empty));

            Assert.DoesNotContain("CA9999", known);
            Assert.Equal("SY-BUILD", problem.Id);
            Assert.Contains("CA9999", problem.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"ruleId":"CA9999","level":"error"}""")]
    [InlineData("""{"ruleId":"CA9999","level":"warning"}""")]
    [InlineData("""{"ruleId":"CA9999"}""")]
    public void KnownCodeThatIsAFinding_IsNotABuildProblem(string result)
    {
        string directory = Directory.CreateTempSubdirectory("sy11a-collector-").FullName;
        try
        {
            string sarifPath = Path.Combine(directory, "App.sarif");
            File.WriteAllText(sarifPath, $$"""{"version":"2.1.0","runs":[{"results":[{{result}}]}]}""");
            CompiledProject[] projects = [new("App", "net10.0", sarifPath)];

            HashSet<string> known = SarifRuleCollector.CollectRuleIds(projects);

            Assert.Empty(BuildClassifier.Classify(Record(Error("CA9999", message: "real finding")), 1, projects, known, string.Empty));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
