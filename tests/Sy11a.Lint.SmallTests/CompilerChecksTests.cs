using Sy11a.Gate;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The compiler, the Csc task assembly and the ErrorLog the build used are checked against the audited SDK and the run
/// directory; each deviation is a SY-BUILDPROP finding at the project file.
/// </summary>
public sealed class CompilerChecksTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private string TaskAssembly => _repo.AuditedRoslyn("Microsoft.Build.Tasks.CodeAnalysis.dll");

    private string Csc => _repo.AuditedRoslyn("bincore", "csc");

    private string CscDll => Csc + ".dll";

    private string Dotnet => Path.Combine(_repo.NetCoreRoot, "dotnet");

    private static BuildEvidenceProject EntryOf(CompiledProject project, BuildEvidenceTask csc) =>
        Project(project.ProjectPath!, project.TargetFramework, [csc]);

    private CheckReport CheckWith(CompiledProject project, string taskAssembly, string? commandLine)
    {
        BuildEvidenceTask healthy = _repo.HealthyCsc(project);
        _repo.Evidence = Record([EntryOf(project, healthy with { TaskAssemblyLocation = taskAssembly, CommandLine = commandLine })]);
        return _repo.Build();
    }

    private static Finding OneBuildProp(CheckReport report)
    {
        Finding finding = Assert.Single(report.Findings);
        Assert.Equal("SY-BUILDPROP", finding.RuleId);
        Assert.Empty(report.Problems);
        return finding;
    }

    [Fact]
    public void AuditedTaskAssemblyAndCompiler_AreClean()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");

        CheckReport report = CheckWith(project, TaskAssembly, Csc + " /noconfig");

        Assert.Equal(CheckStatus.Clean, report.Status);
        Assert.Empty(report.Findings);
        Assert.Empty(report.Problems);
    }

    [Fact]
    public void TaskAssemblyElsewhere_IsABuildPropFindingNamingBothPaths()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");
        string elsewhere = _repo.OutsidePath("copy/Microsoft.Build.Tasks.CodeAnalysis.dll");

        Finding finding = OneBuildProp(CheckWith(project, elsewhere, Csc + " /noconfig"));

        Assert.Contains("task assembly", finding.Message, StringComparison.Ordinal);
        Assert.Contains(TaskAssembly, finding.Message, StringComparison.Ordinal);
        Assert.Contains(elsewhere, finding.Message, StringComparison.Ordinal);
        Assert.Equal("App/App.csproj", finding.Path);
    }

    [Fact]
    public void TaskAssemblyThatOnlyEndsWithTheAuditedPath_IsAFinding()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");

        Finding finding = OneBuildProp(CheckWith(project, "/evil" + TaskAssembly, Csc + " /noconfig"));

        Assert.Contains("task assembly", finding.Message, StringComparison.Ordinal);
    }

    private const string BackslashReason = "contains '\\', which is not a path separator on this platform";

    // #841: on Unix a backslash is a name character, so the audited path spelled with one names another file.
    [Fact]
    public void OnUnix_TaskAssemblySpelledWithABackslash_IsAFindingNamingTheBackslashReason()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        CompiledProject project = _repo.AddRecorded("App", "net10.0");
        string spelled = _repo.AuditedRoslyn() + "\\Microsoft.Build.Tasks.CodeAnalysis.dll";

        Finding finding = OneBuildProp(CheckWith(project, spelled, Csc + " /noconfig"));

        Assert.Contains("task assembly", finding.Message, StringComparison.Ordinal);
        Assert.EndsWith($"; {spelled.Replace("\\", "\\\\", StringComparison.Ordinal)} {BackslashReason}", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("csc")]
    [InlineData("csc.exe")]
    [InlineData("dotnet")]
    public void OnUnix_CompilerFirstTokenSpelledWithABackslash_IsAFindingNamingTheBackslashReason(string kind)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        CompiledProject project = _repo.AddRecorded("App", "net10.0");
        string first = kind is "dotnet" ? _repo.NetCoreRoot + "\\dotnet" : _repo.AuditedRoslyn("bincore") + "\\" + kind;
        string commandLine = kind is "dotnet" ? $"{first} exec {CscDll} /noconfig" : first + " /noconfig";

        Finding finding = OneBuildProp(CheckWith(project, TaskAssembly, commandLine));

        Assert.Contains("not invoked from the audited SDK", finding.Message, StringComparison.Ordinal);
        Assert.EndsWith($"; {first.Replace("\\", "\\\\", StringComparison.Ordinal)} {BackslashReason}", finding.Message, StringComparison.Ordinal);
    }

    // #1221: the recorded task assembly and compiler paths come from the build, so they reach the message neutralised.
    [Fact]
    public void TaskAssemblyWithALineBreakAndABacktick_IsReportedEscaped()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");
        string spelled = _repo.OutsidePath("copy\n`x/Microsoft.Build.Tasks.CodeAnalysis.dll");

        Finding finding = OneBuildProp(CheckWith(project, spelled, Csc + " /noconfig"));

        Assert.Contains("the build loaded '" + _repo.OutsidePath("copy\\u000A\\u0060x/Microsoft.Build.Tasks.CodeAnalysis.dll") + "'", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', finding.Message);
        Assert.DoesNotContain('`', finding.Message);
    }

    [Fact]
    public void CompilerFirstTokenWithABacktickAndABidiControl_IsReportedEscaped()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");
        string first = _repo.OutsidePath("ev`\u202Eil/csc");

        Finding finding = OneBuildProp(CheckWith(project, TaskAssembly, first + " /noconfig"));

        Assert.Contains(_repo.OutsidePath("ev\\u0060\\u202Eil/csc"), finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('`', finding.Message);
        Assert.DoesNotContain('\u202E', finding.Message);
    }

    [Fact]
    public void CompilerPathThatOnlyEndsWithTheAuditedPath_IsAFinding()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");

        Finding finding = OneBuildProp(CheckWith(project, TaskAssembly, "/evil" + Csc + " /noconfig"));

        Assert.Contains("not invoked from the audited SDK", finding.Message, StringComparison.Ordinal);
        Assert.Contains("/evil" + Csc, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CompilerOutsideTheSdk_IsAFinding()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");

        Finding finding = OneBuildProp(CheckWith(project, TaskAssembly, _repo.OutsidePath("csc-copy/csc") + " /noconfig"));

        Assert.Contains("not invoked from the audited SDK", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DotnetExecOfTheAuditedCscDll_IsClean(bool quoted)
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");
        string commandLine = quoted
            ? $"\"{Dotnet}\" exec \"{CscDll}\" /noconfig"
            : $"{Dotnet} exec {CscDll} /noconfig";

        CheckReport report = CheckWith(project, TaskAssembly, commandLine);

        Assert.Empty(report.Findings);
        Assert.Empty(report.Problems);
    }

    [Fact]
    public void QuotedAuditedCscPath_IsClean()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");

        Assert.Empty(CheckWith(project, TaskAssembly, $"\"{Csc}\" /noconfig").Findings);
    }

    // The dotnet branch matches as on c31cc26: `bincore/csc` or `bincore/csc.exe` as the first token, or `dotnet exec bincore/csc.dll`.
    [Fact]
    public void AuditedCscExe_AsTheFirstToken_IsClean()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");

        Assert.Empty(CheckWith(project, TaskAssembly, Csc + ".exe /noconfig").Findings);
    }

    [Fact]
    public void AuditedCscDll_AsTheFirstToken_IsAFinding()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");

        Finding finding = OneBuildProp(CheckWith(project, TaskAssembly, CscDll + " /noconfig"));

        Assert.Contains("not invoked from the audited SDK", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DotnetExecOfTheCscWithoutTheDllExtension_IsAFinding()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");

        Finding finding = OneBuildProp(CheckWith(project, TaskAssembly, $"{Dotnet} exec {Csc} /noconfig"));

        Assert.Contains("not invoked from the audited SDK", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AuditedCompilerWithDifferentCase_IsAFindingBecauseTheDotnetBranchComparesOrdinal()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");
        string recased = Csc[..^"csc".Length] + "CSC";

        Finding finding = OneBuildProp(CheckWith(project, TaskAssembly, recased + " /noconfig"));

        Assert.Contains("not invoked from the audited SDK", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AuditedTaskAssemblyWithDifferentCase_IsAFindingBecauseTheDotnetBranchComparesOrdinal()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");
        string recased = TaskAssembly[..^"CodeAnalysis.dll".Length] + "CODEANALYSIS.DLL";

        Finding finding = OneBuildProp(CheckWith(project, recased, Csc + " /noconfig"));

        Assert.Contains("task assembly", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DotnetExecOfAnotherDll_IsAFinding()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");

        Finding finding = OneBuildProp(CheckWith(project, TaskAssembly, $"{Dotnet} exec {_repo.OutsidePath("csc.dll")} /noconfig"));

        Assert.Contains("not invoked from the audited SDK", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NoCommandLine_IsAFinding(string? commandLine)
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");

        Finding finding = OneBuildProp(CheckWith(project, TaskAssembly, commandLine));

        Assert.Contains("no command line", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ErrorLogOutsideTheRunDirectory_IsAFinding()
    {
        string inRepository = _repo.FullPath("artifacts/" + Guid.NewGuid().ToString("D") + ".sarif");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", inRepository);
        _repo.Evidence = Record([EntryOf(project, _repo.HealthyCsc(project))]);

        Finding finding = OneBuildProp(_repo.Build());

        Assert.Contains(inRepository, finding.Message, StringComparison.Ordinal);
        Assert.Contains("run directory", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ErrorLogWithANonGuidName_IsAFinding()
    {
        string named = Path.Combine(_repo.RunDir, "App.sarif");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", named);
        _repo.Evidence = Record([EntryOf(project, _repo.HealthyCsc(project))]);

        Finding finding = OneBuildProp(_repo.Build());

        Assert.Contains(named, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ErrorLogBelowTheRunDirectory_IsAFinding()
    {
        string nested = Path.Combine(_repo.RunDir, "nested", Guid.NewGuid().ToString("D") + ".sarif");
        CompiledProject project = _repo.AddRecorded("App", "net10.0", nested);
        _repo.Evidence = Record([EntryOf(project, _repo.HealthyCsc(project))]);

        _ = OneBuildProp(_repo.Build());
    }

    [Fact]
    public void ErrorLogSharedByTwoProjects_IsAFindingAtTheSecond()
    {
        string shared = Path.Combine(_repo.RunDir, Guid.NewGuid().ToString("D") + ".sarif");
        CompiledProject first = _repo.AddRecorded("First", "net10.0", shared);
        CompiledProject second = _repo.AddRecorded("Second", "net10.0", shared);
        _repo.Evidence = Record([EntryOf(first, _repo.HealthyCsc(first)), EntryOf(second, _repo.HealthyCsc(second))]);

        Finding finding = OneBuildProp(_repo.Build());

        Assert.Contains("share the same ErrorLog", finding.Message, StringComparison.Ordinal);
        Assert.Equal("Second/Second.csproj", finding.Path);
    }

    [Fact]
    public void MissingErrorLog_IsAFindingAndNoNoSarifProblem()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0", sarifPath: string.Empty);
        _repo.Evidence = Record([EntryOf(project, _repo.HealthyCsc(project))]);

        Finding finding = OneBuildProp(_repo.Build());

        Assert.Contains("without an ErrorLog", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutARecord_NoCompilerCheckRuns()
    {
        _ = _repo.AddRecorded("App", "net10.0");

        CheckReport report = _repo.Build();

        Assert.Equal(CheckStatus.Clean, report.Status);
    }
}
