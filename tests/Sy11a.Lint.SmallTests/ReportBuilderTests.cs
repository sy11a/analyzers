using System.Globalization;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

public sealed class ReportBuilderTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    [Fact]
    public void NoResults_IsClean()
    {
        _ = _repo.AddProject("App", "net10.0");

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Clean, report.Status);
        Assert.Equal(0, report.ExitCode);
        Assert.Empty(report.Findings);
        Assert.Empty(report.Problems);
    }

    [Fact]
    public void NotesAndSuppressedResults_AreNotFindings()
    {
        string file = _repo.WriteSource("A.cs", "class A { }");
        _ = _repo.AddProject("App", "net10.0",
            new Diag("IDE0001", "note", file),
            new Diag("CA1000", "none", file),
            new Diag("MA0001", "warning", file, Suppressed: true));

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Clean, report.Status);
        Assert.Equal(0, report.ExitCode);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void WarningAndError_AreFindings()
    {
        string file = _repo.WriteSource("A.cs", "class A { }");
        _ = _repo.AddProject("App", "net10.0",
            new Diag("MA0001", "warning", file, 1),
            new Diag("CS0103", "error", file, 2));

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Findings, report.Status);
        Assert.Equal(1, report.ExitCode);
        Assert.Equal(["error", "warning"], [.. report.Findings.Select(f => f.Level).Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public void AbsentLevel_CountsAsWarning()
    {
        string file = _repo.WriteSource("A.cs", "class A { }");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", Level: null, file));

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Findings, report.Status);
        Assert.Equal("warning", Assert.Single(report.Findings).Level);
    }

    [Fact]
    public void SameDiagnosticFromTwoProjectsAndTfms_IsOneFindingWithBoth()
    {
        string file = _repo.WriteSource("Shared/A.cs", "class A { }");
        _ = _repo.AddProject("Zeta", "net9.0", new Diag("MA0001", "warning", file, 3, 5));
        _ = _repo.AddProject("Alpha", "net10.0", new Diag("MA0001", "warning", file, 3, 5));
        _ = _repo.AddProject("Alpha", "net8.0", new Diag("MA0001", "warning", file, 3, 5));

        CheckReport report = _repo.Build();

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal(["Alpha", "Zeta"], finding.Projects);
        Assert.Equal(["net10.0", "net8.0", "net9.0"], finding.TargetFrameworks);
    }

    [Fact]
    public void DifferentLocationsOrMessages_AreNotMerged()
    {
        string file = _repo.WriteSource("A.cs", "class A { }");
        _ = _repo.AddProject("App", "net10.0",
            new Diag("MA0001", "warning", file, 1, 1, "one"),
            new Diag("MA0001", "warning", file, 1, 1, "two"),
            new Diag("MA0001", "warning", file, 2, 1, "one"));

        Assert.Equal(3, _repo.Build().Findings.Count);
    }

    [Fact]
    public void Findings_AreSortedByRulePathLineColumn()
    {
        string a = _repo.WriteSource("A.cs", "x");
        string b = _repo.WriteSource("B.cs", "x");
        _ = _repo.AddProject("App", "net10.0",
            new Diag("MA0002", "warning", a, 1, 1),
            new Diag("MA0001", "warning", b, 1, 1),
            new Diag("MA0001", "warning", a, 5, 1),
            new Diag("MA0001", "warning", a, 2, 9),
            new Diag("MA0001", "warning", a, 2, 3));

        CheckReport report = _repo.Build();

        Assert.Equal(
            ["MA0001 A.cs 2:3", "MA0001 A.cs 2:9", "MA0001 A.cs 5:1", "MA0001 B.cs 1:1", "MA0002 A.cs 1:1"],
            [.. report.Findings.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.RuleId} {f.Path} {f.StartLine}:{f.StartColumn}"))]);
        Assert.Equal(["MA0001", "MA0002"], [.. report.Rules.Select(r => r.Id)]);
    }

    [Fact]
    public void RuleTitle_ComesFromLogOrFallsBackToId()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));
        _ = _repo.AddRaw("Bare", "net10.0", /*lang=json,strict*/ """
            {"version":"2.1.0","runs":[{"tool":{"driver":{"name":"c","version":"4.14.0"}},"results":[
              {"ruleId":"XX9999","level":"warning","message":{"text":"m"},
               "locations":[{"physicalLocation":{"artifactLocation":{"uri":"A.cs"},"region":{"startLine":1}}}]}]}]}
            """);

        CheckReport report = _repo.Build();

        Assert.Equal("Title of MA0001", report.Rules.Single(r => r.Id is "MA0001").Title);
        Assert.Equal("XX9999", report.Rules.Single(r => r.Id is "XX9999").Title);
    }

    [Fact]
    public void Catalog_WinsOverLogAndCopiesText()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));
        _repo.Catalog = RuleCatalog.Parse(/*lang=json,strict*/ """
            {"rules":[{"id":"MA0001","title":"Catalog title","description":"Catalog description",
              "helpUri":"https://catalog.test/MA0001","text":{"why":"W","do":"D","not":"N"}}]}
            """);

        RuleInfo rule = Assert.Single(_repo.Build().Rules);

        Assert.Equal("Catalog title", rule.Title);
        Assert.Equal("Catalog description", rule.FullDescription);
        Assert.Equal(new Uri("https://catalog.test/MA0001"), rule.HelpUri);
        Assert.Equal("W", rule.Why);
        Assert.Equal("D", rule.Do);
        Assert.Equal("N", rule.Not);
    }

    [Fact]
    public void Catalog_EmptyFieldsKeepLogValues()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));
        _repo.Catalog = RuleCatalog.Parse(/*lang=json,strict*/ """{"rules":[{"id":"MA0001","title":"","description":"","helpUri":""}]}""");

        RuleInfo rule = Assert.Single(_repo.Build().Rules);

        Assert.Equal("Title of MA0001", rule.Title);
        Assert.Equal("Full text of MA0001", rule.FullDescription);
        Assert.Equal(new Uri("https://example.test/MA0001"), rule.HelpUri);
        Assert.Null(rule.Why);
        Assert.Null(rule.Do);
        Assert.Null(rule.Not);
    }

    [Fact]
    public void Catalog_WithoutTheRule_KeepsLogValues()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));
        _repo.Catalog = RuleCatalog.Parse(/*lang=json,strict*/ """{"rules":[{"id":"MA0002","title":"Other","text":{"why":"W","do":"D","not":"N"}}]}""");

        RuleInfo rule = Assert.Single(_repo.Build().Rules);

        Assert.Equal("Title of MA0001", rule.Title);
        Assert.Equal(new Uri("https://example.test/MA0001"), rule.HelpUri);
        Assert.Null(rule.Why);
    }

    [Fact]
    public void MissingLogFile_IsNoSarifProblem()
    {
        _ = _repo.AddRaw("App", "net10.0", content: null);

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal(2, report.ExitCode);
        ToolProblem problem = Assert.Single(report.Problems);
        Assert.Equal("SY-NOSARIF", problem.Id);
        Assert.Contains("App", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not json {")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData(/*lang=json,strict*/ """{"version":"2.1.0"}""")]
    public void InvalidOrEmptyLog_IsNoSarifProblem(string content)
    {
        _ = _repo.AddRaw("App", "net10.0", content);

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal("SY-NOSARIF", Assert.Single(report.Problems).Id);
    }

    // Opus review minor 9 of 92985711: the project name is consumer-controlled; in the SY-NOSARIF problems of
    // SarifLogReader (missing, invalid, null log) and ReportBuilder (a log without runs) a backtick, a line break and a bidi
    // override in it are written out once (not escaped twice). 92985711 quoted the name raw.
    private const string HostileName = "App`\n\u202EX";
    private const string HostileNameShown = "App\\u0060\\u000A\\u202EX";

    // The target framework, the compiler's message and the parser's message reach the same problems; since 98952d3c the
    // whole message is neutralised once, so each is written out too (73b133a6 neutralised the project name only).
    private const string HostileFramework = "net10.0`\n\u202E";
    private const string HostileFrameworkShown = "net10.0\\u0060\\u000A\\u202E";

    private static readonly Func<CompiledProject, CompiledProject> _withHostileName = static p => p with { ProjectName = HostileName };

    private static readonly Func<CompiledProject, CompiledProject> _withHostileFramework = static p => p with { TargetFramework = HostileFramework };

    [Theory]
    [InlineData(null)]
    [InlineData("not json {")]
    [InlineData("null")]
    [InlineData("{}")]
    public void ANoSarifProblemOfAProjectWithAHostileName_NamesItNeutralised(string? content) =>
        Assert.StartsWith(HostileNameShown + " (net10.0): ", NoSarifOf(content, _withHostileName).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData(null)]
    [InlineData("not json {")]
    [InlineData("null")]
    [InlineData("{}")]
    public void ANoSarifProblemOfAProjectWithAHostileTargetFramework_NamesItNeutralised(string? content) =>
        Assert.StartsWith("App (" + HostileFrameworkShown + "): ", NoSarifOf(content, _withHostileFramework).Message, StringComparison.Ordinal);

    // The parser quotes the character it refused: a backtick at the start of the log is written out, once.
    [Fact]
    public void AnInvalidSarifWhoseParserMessageQuotesABacktick_ShowsItNeutralised() =>
        Assert.Matches(@"^App \(net10\.0\): invalid SARIF: '\\u0060' is an invalid start of a value\.", NoSarifOf("`", static p => p).Message);

    [Fact]
    public void AToolFailureOfAProjectWithAHostileName_NamesItNeutralised() =>
        Assert.Equal(HostileNameShown + " (net10.0): boom", ToolFailureOf("boom", _withHostileName));

    [Fact]
    public void AToolFailureOfAProjectWithAHostileTargetFramework_NamesItNeutralised() =>
        Assert.Equal("App (" + HostileFrameworkShown + "): boom", ToolFailureOf("boom", _withHostileFramework));

    [Fact]
    public void AToolFailureWhoseCompilerMessageHoldsABacktickALineBreakAndABidiOverride_ShowsItNeutralised() =>
        Assert.Equal("App (net10.0): boom\\u0060\\u000A\\u202E", ToolFailureOf("boom`\n\u202E", static p => p));

    // The one SY-NOSARIF problem of a project added with the SARIF log `content` (null: no file), then reconfigured.
    private ToolProblem NoSarifOf(string? content, Func<CompiledProject, CompiledProject> configure)
    {
        _ = _repo.AddRaw("App", "net10.0", content);
        _repo.ReconfigureLast(configure);
        ToolProblem problem = Assert.Single(_repo.Build().Problems);
        Assert.Equal("SY-NOSARIF", problem.Id);
        return problem;
    }

    // The message of the one AD0001 problem of a project whose log reports AD0001 with `message`, then reconfigured.
    private string ToolFailureOf(string message, Func<CompiledProject, CompiledProject> configure)
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("AD0001", "warning", file, Message: message));
        _repo.ReconfigureLast(configure);
        ToolProblem problem = Assert.Single(_repo.Build().Problems);
        Assert.Equal("AD0001", problem.Id);
        return problem.Message;
    }

    [Theory]
    [InlineData("AD0001", "note", false)]
    [InlineData("AD0001", "warning", false)]
    [InlineData("CS8032", "none", false)]
    [InlineData("CS9057", "warning", true)]
    [InlineData("CS9057", null, true)]
    [InlineData("CS8784", "warning", false)]
    [InlineData("CS8784", "error", false)]
    [InlineData("CS8784", "warning", true)]
    [InlineData("CS8785", "warning", false)]
    [InlineData("CS8785", "error", false)]
    [InlineData("CS8785", "warning", true)]
    public void ToolFailureDiagnostics_AreProblemsAtAnyLevelEvenWhenSuppressed(string id, string? level, bool suppressed)
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag(id, level, file, Message: "boom", Suppressed: suppressed));

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal(2, report.ExitCode);
        ToolProblem problem = Assert.Single(report.Problems);
        Assert.Equal(id, problem.Id);
        Assert.Contains("boom", problem.Message, StringComparison.Ordinal);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void ExtraProblems_MakeStatusErrorEvenWithFindings()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));

        CheckReport report = _repo.Build(new ToolProblem("SY-BUILD", "restore failed"));

        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal(2, report.ExitCode);
        Assert.Equal("SY-BUILD", Assert.Single(report.Problems).Id);
        _ = Assert.Single(report.Findings);
    }

    [Fact]
    public void ExtraProblemsAlone_AreError()
    {
        CheckReport report = _repo.Build(new ToolProblem("SY-BUILD", "restore failed"));

        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal(2, report.ExitCode);
    }

    [Fact]
    public void Paths_AreRepositoryRelativeWithForwardSlashes()
    {
        string file = _repo.WriteSource(Path.Combine("src", "Lib", "A.cs"), "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));

        CheckReport report = _repo.Build();

        Assert.Equal("src/Lib/A.cs", Assert.Single(report.Findings).Path);
    }

    [Fact]
    public void PathWithSpace_IsDecoded()
    {
        string file = _repo.WriteSource(Path.Combine("my dir", "A b.cs"), "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file));

        Assert.Equal("my dir/A b.cs", Assert.Single(_repo.Build().Findings).Path);
    }

    [Fact]
    public void FileOutsideRoot_StaysAbsolute()
    {
        string outside = _repo.OutsidePath("Gen.cs");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", outside));

        string path = Assert.Single(_repo.Build().Findings).Path;

        Assert.Equal(outside.Replace('\\', '/'), path);
    }

    [Fact]
    public void FindingWithoutLocation_HasEmptyPath()
    {
        string file = _repo.WriteSource("A.cs", "x");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file, NoLocation: true));

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(string.Empty, finding.Path);
        Assert.Equal(0, finding.StartLine);
    }

    [Fact]
    public void SourceLogs_AreRepositoryRelative()
    {
        _ = _repo.AddProject("App", "net10.0");

        string log = Assert.Single(_repo.Build().SourceLogs);

        Assert.Equal("artifacts/App.net10.0.sarif", log);
    }

    // Decision 0009: the SY-SANDBOX note rides on a report without changing its status or exit code.
    [Fact]
    public void UnsandboxedPlatform_OnACleanBuild_IsCleanWithExactlyTheSandboxNote()
    {
        _ = _repo.AddProject("App", "net10.0");
        _repo.UnsandboxedPlatform = true;

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Clean, report.Status);
        Assert.Equal(0, report.ExitCode);
        Finding note = Assert.Single(report.Findings);
        Assert.Equal("SY-SANDBOX", note.RuleId);
        Assert.Equal("note", note.Level);
        Assert.Equal(string.Empty, note.Path);
        Assert.Contains("SY-SANDBOX", report.Rules.Select(r => r.Id), StringComparer.Ordinal);
    }

    [Fact]
    public void SandboxedPlatform_HasNoSandboxNote()
    {
        _ = _repo.AddProject("App", "net10.0");

        CheckReport report = _repo.Build();

        Assert.Empty(report.Findings);
        Assert.DoesNotContain("SY-SANDBOX", report.Rules.Select(r => r.Id), StringComparer.Ordinal);
    }

    [Fact]
    public void UnsandboxedPlatform_WithARealFinding_ExitsOneAndKeepsTheNote()
    {
        string file = _repo.WriteSource("A.cs", "class A { }");
        _ = _repo.AddProject("App", "net10.0", new Diag("MA0001", "warning", file, 1));
        _repo.UnsandboxedPlatform = true;

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Findings, report.Status);
        Assert.Equal(1, report.ExitCode);
        Assert.Equal(["MA0001", "SY-SANDBOX"], [.. report.Findings.Select(f => f.RuleId).Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public void UnsandboxedPlatform_WithAProblem_StillExitsTwo()
    {
        _ = _repo.AddProject("App", "net10.0");
        _repo.UnsandboxedPlatform = true;

        CheckReport report = _repo.Build(new ToolProblem("SY-BUILD", "restore failed"));

        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal(2, report.ExitCode);
    }

    // maintainer rule: nothing but the parameter makes a finding a note. A SARIF result at level "note" (what a
    // severity=suggestion in a globalconfig makes the compiler emit) is no finding with or without the flag - the same
    // result either way, so the flag cannot be used to hide or to create an exit code.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANoteLevelSarifResult_ChangesNothingWhetherOrNotThePlatformIsUnsandboxed(bool unsandboxed)
    {
        string file = _repo.WriteSource("A.cs", "class A { }");
        _ = _repo.AddProject("App", "net10.0", new Diag("CA1822", "note", file, 1));
        _repo.UnsandboxedPlatform = unsandboxed;

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Clean, report.Status);
        Assert.Equal(0, report.ExitCode);
        Assert.DoesNotContain(report.Findings, f => f.RuleId is "CA1822");
    }

    // The configured downgrade itself (the severity line in an .editorconfig) is a finding, so it exits 1 with and
    // without the note.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALoweredSeverityInTheConfig_StillExitsOneWhetherOrNotThePlatformIsUnsandboxed(bool unsandboxed)
    {
        _repo.Catalog = TestRepo.CatalogOf(("CA1861", "error"));
        string config = _repo.WriteSource(".editorconfig", "root = true", "[*.cs]", "dotnet_diagnostic.CA1861.severity = suggestion");
        _ = _repo.AddScanned("App", "net10.0", p => p with { ConfigFiles = [_repo.MainConfigPath, config] });
        _repo.UnsandboxedPlatform = unsandboxed;

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Findings, report.Status);
        Assert.Equal(1, report.ExitCode);
        Assert.Contains(report.Findings, f => f.RuleId is "SY-SEVERITY");
    }

    // Only the built-in note is exempt: a SY-SANDBOX result that comes out of the build, with a path, is a finding.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASandboxRuleResultFromTheBuild_IsNotExempt(bool unsandboxed)
    {
        string file = _repo.WriteSource("A.cs", "class A { }");
        _ = _repo.AddProject("App", "net10.0", new Diag("SY-SANDBOX", "warning", file, 1));
        _repo.UnsandboxedPlatform = unsandboxed;

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Findings, report.Status);
        Assert.Equal(1, report.ExitCode);
        Assert.Contains(report.Findings, f => f.RuleId is "SY-SANDBOX" && f.Path.Length > 0);
    }
}
