using Sy11a.Gate;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The findings come from the SARIF the build wrote, so the unsuppressed results must equal the diagnostics the build logger
/// saw the compiler raise. Any difference is a tool problem (SY-EVIDENCE), never a quiet pass.
/// </summary>
public sealed class EvidenceCrossCheckTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private static BuildEvidenceDiagnostic Logged(CompiledProject project, string code, string file, int line = 1, int column = 1, string severity = "warning", string taskName = "Csc", string? tfm = null) =>
        Diagnostic(severity, code, file, line, column, project.ProjectPath, tfm ?? project.TargetFramework, taskName);

    private CheckReport CheckWith(CompiledProject project, params BuildEvidenceDiagnostic[] logged)
    {
        _repo.Evidence = Record([Project(project.ProjectPath!, project.TargetFramework, [_repo.HealthyCsc(project)])], logged);
        return _repo.Build();
    }

    private static ToolProblem Disagreement(CheckReport report)
    {
        ToolProblem problem = Assert.Single(report.Problems);
        Assert.Equal("SY-EVIDENCE", problem.Id);
        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal(2, report.ExitCode);
        return problem;
    }

    [Fact]
    public void LoggerAndSarifAgree_NothingIsReportedBeyondTheFindings()
    {
        string file = _repo.WriteSource("A.cs", "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null,
            new Diag("MA0001", "warning", file, 3, 5), new Diag("CS0103", "error", file, 7, 9));

        CheckReport report = CheckWith(project,
            Logged(project, "MA0001", file, 3, 5),
            Logged(project, "CS0103", file, 7, 9, severity: "error"));

        Assert.Empty(report.Problems);
        Assert.Equal(["CS0103", "MA0001"], [.. report.Findings.Select(f => f.RuleId).Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public void SarifResultMissing_IsAnEvidenceProblemNamingTheProjectAndTheResult()
    {
        string file = _repo.WriteSource("A.cs", "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null, new Diag("MA0001", "warning", file, 3, 5));

        ToolProblem problem = Disagreement(CheckWith(project,
            Logged(project, "MA0001", file, 3, 5),
            Logged(project, "CA1822", file, 9, 2)));

        Assert.Contains("App (net10.0)", problem.Message, StringComparison.Ordinal);
        Assert.Contains("only in the logger: CA1822@" + file + "(9,2)", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("only in the SARIF", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtraSarifResult_IsAnEvidenceProblem()
    {
        string file = _repo.WriteSource("A.cs", "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null,
            new Diag("MA0001", "warning", file, 3, 5), new Diag("MA0002", "error", file, 4, 1));

        ToolProblem problem = Disagreement(CheckWith(project, Logged(project, "MA0001", file, 3, 5)));

        Assert.Contains("only in the SARIF: MA0002@" + file + "(4,1)", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("only in the logger", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Pragma Directive")]
    [InlineData("SuppressMessageAttribute")]
    public void SarifResultThatGainedASuppression_IsAnEvidenceProblem(string suppressionType)
    {
        string file = _repo.WriteSource("A.cs", "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null,
            new Diag("MA0001", "warning", file, 3, 5, Suppressions: [new DiagSuppression(suppressionType, "x")]));

        ToolProblem problem = Disagreement(CheckWith(project, Logged(project, "MA0001", file, 3, 5)));

        Assert.Contains("only in the logger: MA0001@" + file + "(3,5)", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SuppressedSarifResultTheLoggerNeverSaw_IsNotADifference()
    {
        string file = _repo.WriteSource("A.cs", "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null, new Diag("MA0001", "warning", file, 3, 5, Suppressed: true));

        CheckReport report = CheckWith(project);

        Assert.Empty(report.Problems);
    }

    [Fact]
    public void FileUriOnTheSarifSideMatchesThePlainPathOnTheLoggerSide()
    {
        string file = _repo.WriteSource(Path.Combine("my dir", "A b.cs"), "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null, new Diag("MA0001", "warning", file, 3, 5));

        CheckReport report = CheckWith(project, Logged(project, "MA0001", file, 3, 5));

        Assert.Empty(report.Problems);
        Assert.Equal("my dir/A b.cs", Assert.Single(report.Findings).Path);
    }

    // #841: on Unix a backslash is a name character, so a path that holds one is never folded into the '/' form of another
    // file. The two sides naming "a\\b.cs" and "a/b.cs" disagree, whichever side holds the backslash.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnUnix_ASourcePathHoldingABackslash_IsNotMatchedToTheSlashSpelling(bool loggerHoldsBackslash)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string slashed = _repo.WriteSource("a/b.cs", "x");
        string backslashed = Path.GetDirectoryName(Path.GetDirectoryName(slashed)) + "/a\\b.cs";
        string sarifFile = loggerHoldsBackslash ? slashed : backslashed;
        string loggerFile = loggerHoldsBackslash ? backslashed : slashed;
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null, new Diag("MA0001", "warning", sarifFile, 3, 5));

        ToolProblem problem = Disagreement(CheckWith(project, Logged(project, "MA0001", loggerFile, 3, 5)));

        Assert.Contains("only in the logger: MA0001@", problem.Message, StringComparison.Ordinal);
        Assert.Contains("only in the SARIF: MA0001@", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OnUnix_TheSameBackslashSpellingOnBothSides_StillAgrees()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string backslashed = _repo.WriteSource("a\\b.cs", "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null, new Diag("MA0001", "warning", backslashed, 3, 5));

        CheckReport report = CheckWith(project, Logged(project, "MA0001", backslashed, 3, 5));

        Assert.Empty(report.Problems);
    }

    [Fact]
    public void AResultWithoutALocation_MatchesALoggerDiagnosticWithoutAFile()
    {
        string file = _repo.WriteSource("A.cs", "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null, new Diag("MA0001", "warning", file, NoLocation: true));

        CheckReport report = CheckWith(project, Logged(project, "MA0001", string.Empty, 0, 0));

        Assert.Empty(report.Problems);
    }

    [Fact]
    public void DiagnosticsOfAnotherTargetFrameworkOfTheSameProject_DoNotCount()
    {
        string file = _repo.WriteSource("A.cs", "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null, new Diag("MA0001", "warning", file, 3, 5));

        CheckReport report = CheckWith(project,
            Logged(project, "MA0001", file, 3, 5),
            Logged(project, "CA1822", file, 9, 2, tfm: "net9.0"));

        Assert.Empty(report.Problems);
    }

    [Fact]
    public void ReleaseDiagnosticOfTheSamePathAndTargetFramework_DoesNotCountAgainstTheOuterConfiguration()
    {
        const string outer = "Debug";
        const string other = "Release";
        string file = _repo.WriteSource("A.cs", "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null, new Diag("MA0001", "warning", file, 3, 5));
        _repo.Evidence = Record(
            [Project(project.ProjectPath!, project.TargetFramework, [_repo.HealthyCsc(project)])],
            [
                Logged(project, "MA0001", file, 3, 5) with { Configuration = outer },
                Logged(project, "CA1822", file, 9, 2) with { Configuration = other },
            ],
            outerConfiguration: outer);

        CheckReport report = _repo.Build();

        Assert.Empty(report.Problems);
    }

    [Fact]
    public void IndexDiagnosticsByProject_KeepsOnlyTheOuterConfigurationsDiagnostics()
    {
        const string path = "/work/Lib/Lib.csproj";
        const string target = "net10.0";
        const string outer = "Debug";
        const string other = "Release";
        BuildEvidence evidence = Record(
            [],
            [
                Diagnostic("warning", "CA1822", "/work/Lib/A.cs", 1, 1, path, target, configuration: outer),
                Diagnostic("warning", "CA1014", "/work/Lib/A.cs", 2, 1, path, target, configuration: other),
                Diagnostic("warning", "CA2000", "/work/Lib/A.cs", 3, 1, path, target, configuration: string.Empty),
            ],
            outerConfiguration: outer);

        Dictionary<(string Path, string TargetFramework), List<BuildEvidenceDiagnostic>> index =
            EvidenceCrossCheck.IndexDiagnosticsByProject(evidence);

        KeyValuePair<(string Path, string TargetFramework), List<BuildEvidenceDiagnostic>> bucket = Assert.Single(index);
        Assert.Equal((path, target), bucket.Key);
        Assert.Equal("CA1822", Assert.Single(bucket.Value).Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Exec")]
    [InlineData("Message")]
    public void DiagnosticOfANonCscTask_DoesNotCount(string taskName)
    {
        string file = _repo.WriteSource("A.cs", "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0");

        CheckReport report = CheckWith(project, Logged(project, "MSB3026", file, taskName: taskName));

        Assert.Empty(report.Problems);
    }

    [Fact]
    public void SarifNotes_AreNotPartOfTheComparison()
    {
        string file = _repo.WriteSource("A.cs", "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null, new Diag("IDE0001", "note", file, 3, 5));

        Assert.Empty(CheckWith(project).Problems);
    }

    [Fact]
    public void AtMostFiveDifferencesAreNamedEachWay()
    {
        string file = _repo.WriteSource("A.cs", "x");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: null,
            [.. Enumerable.Range(1, 7).Select(i => new Diag("SA" + i.ToString("0000", System.Globalization.CultureInfo.InvariantCulture), "warning", file, i, 1))]);

        ToolProblem problem = Disagreement(CheckWith(project,
            [.. Enumerable.Range(1, 8).Select(i => Logged(project, "LG" + i.ToString("0000", System.Globalization.CultureInfo.InvariantCulture), file, i, 1))]));

        Assert.Contains("LG0001", problem.Message, StringComparison.Ordinal);
        Assert.Contains("LG0005", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("LG0006", problem.Message, StringComparison.Ordinal);
        Assert.Contains("(+3 more)", problem.Message, StringComparison.Ordinal);
        Assert.Contains("SA0005", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SA0006", problem.Message, StringComparison.Ordinal);
        Assert.Contains("(+2 more)", problem.Message, StringComparison.Ordinal);
        Assert.Contains("disagree on 15 result(s)", problem.Message, StringComparison.Ordinal);
    }
}
