using Sy11a.Gate;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Lint.Tests;

/// <summary>
/// With <c>build.tool: msbuild</c> the audited-SDK pin does not apply: the Csc task assembly and the compiler must lie under the
/// resolved MSBuild root (R-002, 0006 step 2). Anything else is a SY-BUILDPROP finding at the project file.
/// </summary>
public sealed class MsBuildCompilerChecksTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    // <outside>/vs/MSBuild is the resolved root; <outside>/vs/MSBuild17 shares its prefix.
    private string Root => Directory.CreateDirectory(_repo.OutsidePath(Path.Combine("vs", "MSBuild"))).FullName;

    private string Sibling => Directory.CreateDirectory(_repo.OutsidePath(Path.Combine("vs", "MSBuild17"))).FullName;

    private string InRoot(params string[] relative) => Path.Combine([Root, "Bin", "Roslyn", .. relative]);

    private CheckReport CheckMsBuild(string taskAssembly, string compiler, string? root = null)
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");
        BuildEvidenceTask healthy = _repo.HealthyCsc(project);
        _repo.Evidence = Record([Project(project.ProjectPath!, project.TargetFramework, [healthy with { TaskAssemblyLocation = taskAssembly, CommandLine = compiler + " /noconfig /errorlog:" + project.SarifPath }])]);
        _repo.AuditSource = CompilerAuditSource.MsBuild;
        _repo.MsBuildRoot = root ?? Root;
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
    public void TaskAssemblyAndCompilerUnderTheMsBuildRoot_AreClean()
    {
        CheckReport report = CheckMsBuild(InRoot("Microsoft.Build.Tasks.CodeAnalysis.dll"), InRoot("csc.exe"));

        Assert.Equal(CheckStatus.Clean, report.Status);
        Assert.Empty(report.Findings);
        Assert.Empty(report.Problems);
    }

    // #841: on Unix a backslash is a name character, so "Bin\\Roslyn\\x" under the root names another file than "Bin/Roslyn/x".
    [Theory]
    [InlineData("task")]
    [InlineData("compiler")]
    public void OnUnix_APathUnderTheMsBuildRootSpelledWithBackslashes_IsAFindingNamingTheBackslashReason(string kind)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string spelledDir = Path.Combine(Root, "Bin") + "\\Roslyn\\";
        string taskAssembly = kind is "task" ? spelledDir + "Microsoft.Build.Tasks.CodeAnalysis.dll" : InRoot("Microsoft.Build.Tasks.CodeAnalysis.dll");
        string compiler = kind is "task" ? InRoot("csc.exe") : spelledDir + "csc.exe";
        string spelled = kind is "task" ? taskAssembly : compiler;

        Finding finding = OneBuildProp(CheckMsBuild(taskAssembly, compiler));

        Assert.EndsWith($"; {spelled.Replace("\\", "\\\\", StringComparison.Ordinal)} contains '\\', which is not a path separator on this platform", finding.Message, StringComparison.Ordinal);
    }

    // #1221: the recorded task assembly path comes from the build, so it reaches the message neutralised.
    [Fact]
    public void TaskAssemblyWithALineBreakAndABacktick_IsReportedEscaped()
    {
        string spelled = _repo.OutsidePath("copy\n`x/Microsoft.Build.Tasks.CodeAnalysis.dll");

        Finding finding = OneBuildProp(CheckMsBuild(spelled, InRoot("csc.exe")));

        Assert.Contains("the build loaded '" + _repo.OutsidePath("copy\\u000A\\u0060x/Microsoft.Build.Tasks.CodeAnalysis.dll") + "'", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', finding.Message);
        Assert.DoesNotContain('`', finding.Message);
    }

    [Fact]
    public void TaskAssemblyOutsideTheMsBuildRoot_IsABuildPropFindingNamingTheRootAndThePath()
    {
        string elsewhere = _repo.OutsidePath("copy/Microsoft.Build.Tasks.CodeAnalysis.dll");

        Finding finding = OneBuildProp(CheckMsBuild(elsewhere, InRoot("csc.exe")));

        Assert.Contains("task assembly", finding.Message, StringComparison.Ordinal);
        Assert.Contains("MSBuild root", finding.Message, StringComparison.Ordinal);
        Assert.Contains(elsewhere, finding.Message, StringComparison.Ordinal);
        Assert.Equal("App/App.csproj", finding.Path);
    }

    [Fact]
    public void CompilerOutsideTheMsBuildRoot_IsABuildPropFinding()
    {
        string elsewhere = _repo.OutsidePath("csc-copy/csc.exe");

        Finding finding = OneBuildProp(CheckMsBuild(InRoot("Microsoft.Build.Tasks.CodeAnalysis.dll"), elsewhere));

        Assert.Contains("Csc was not invoked", finding.Message, StringComparison.Ordinal);
        Assert.Contains(elsewhere, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TaskAssemblyInASiblingDirectorySharingThePrefix_IsNotUnderTheRoot()
    {
        string sibling = Path.Combine(Sibling, "Bin", "Roslyn", "Microsoft.Build.Tasks.CodeAnalysis.dll");

        Finding finding = OneBuildProp(CheckMsBuild(sibling, InRoot("csc.exe")));

        Assert.Contains("task assembly", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CompilerInASiblingDirectorySharingThePrefix_IsNotUnderTheRoot()
    {
        string sibling = Path.Combine(Sibling, "Bin", "Roslyn", "csc.exe");

        Finding finding = OneBuildProp(CheckMsBuild(InRoot("Microsoft.Build.Tasks.CodeAnalysis.dll"), sibling));

        Assert.Contains("Csc was not invoked", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PathThatLeavesTheRootThroughADotDotSegment_IsNotUnderTheRoot()
    {
        string escaping = Path.Combine(Root, "Bin", "..", "..", "evil", "Microsoft.Build.Tasks.CodeAnalysis.dll");

        Finding finding = OneBuildProp(CheckMsBuild(escaping, InRoot("csc.exe")));

        Assert.Contains("task assembly", finding.Message, StringComparison.Ordinal);
    }

    // The pin is the exact path <root>/Bin/Roslyn/csc.exe, not "anywhere under the root".
    [Theory]
    [InlineData("Tools/csc.exe")]
    [InlineData("Bin/csc.exe")]
    [InlineData("Bin/Roslyn/other/csc.exe")]
    [InlineData("Bin/Roslyn/csc.exe.bak")]
    [InlineData("Bin/Roslyn/CSC2.exe")]
    public void CompilerUnderTheRootButNotAtTheExactPin_IsABuildPropFinding(string relative)
    {
        string underRoot = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

        Finding finding = OneBuildProp(CheckMsBuild(InRoot("Microsoft.Build.Tasks.CodeAnalysis.dll"), underRoot));

        Assert.Contains("Csc was not invoked", finding.Message, StringComparison.Ordinal);
        Assert.Contains(underRoot, finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Tools/Microsoft.Build.Tasks.CodeAnalysis.dll")]
    [InlineData("Bin/Microsoft.Build.Tasks.CodeAnalysis.dll")]
    [InlineData("Bin/Roslyn/other/Microsoft.Build.Tasks.CodeAnalysis.dll")]
    [InlineData("Bin/Roslyn/Microsoft.Build.Tasks.CodeAnalysis.dll.bak")]
    public void TaskAssemblyUnderTheRootButNotAtTheExactPin_IsABuildPropFinding(string relative)
    {
        string underRoot = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

        Finding finding = OneBuildProp(CheckMsBuild(underRoot, InRoot("csc.exe")));

        Assert.Contains("task assembly", finding.Message, StringComparison.Ordinal);
        Assert.Contains(underRoot, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExactPinsWithTheCompilerArguments_AreCleanSoThePinIsNotJustRejectingEverything()
    {
        CheckReport report = CheckMsBuild(InRoot("Microsoft.Build.Tasks.CodeAnalysis.dll"), "\"" + InRoot("csc.exe") + "\"");

        Assert.Equal(CheckStatus.Clean, report.Status);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void TheAuditedDotnetSdkCompiler_DoesNotSatisfyAnMsBuildBuild()
    {
        CheckReport report = CheckMsBuild(_repo.AuditedRoslyn("Microsoft.Build.Tasks.CodeAnalysis.dll"), _repo.AuditedRoslyn("bincore", "csc"));

        Assert.All(report.Findings, f => Assert.Equal("SY-BUILDPROP", f.RuleId));
        Assert.Contains(report.Findings, f => f.Message.Contains("task assembly", StringComparison.Ordinal));
        Assert.Contains(report.Findings, f => f.Message.Contains("Csc was not invoked", StringComparison.Ordinal));
    }

    [Fact]
    public void Dotnet_StillPinsTheAuditedSdk_WhateverMsBuildRootIsGiven()
    {
        CheckReport report = BuildRecorded(CompilerAuditSource.Dotnet, Root);

        Assert.Equal(CheckStatus.Clean, report.Status);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void Dotnet_ACompilerUnderTheMsBuildRootIsStillAFinding()
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");
        BuildEvidenceTask healthy = _repo.HealthyCsc(project);
        _repo.Evidence = Record([Project(project.ProjectPath!, project.TargetFramework, [healthy with { TaskAssemblyLocation = InRoot("Microsoft.Build.Tasks.CodeAnalysis.dll"), CommandLine = InRoot("csc.exe") + " /noconfig" }])]);
        _repo.AuditSource = CompilerAuditSource.Dotnet;
        _repo.MsBuildRoot = Root;

        CheckReport report = _repo.Build();

        Assert.Contains(report.Findings, f => string.Equals(f.RuleId, "SY-BUILDPROP", StringComparison.Ordinal));
    }

    // A recorded path was absolute when MSBuild wrote it (%(FullPath)); a relative one would be resolved against the lint's own
    // working directory and could land exactly on the pin (#467 item 1). Here the root sits under the working directory, so the
    // relative form does resolve to the pin, and still never matches; the absolute form under the same root is clean.
    [Fact]
    public void RelativeCompilerPathThatResolvesToThePinFromTheWorkingDirectory_IsABuildPropFinding()
    {
        using CwdRoot root = new();
        string relative = CwdRoot.Relative(root.Pin("csc.exe"));

        Finding finding = OneBuildProp(CheckMsBuild(root.Pin("Microsoft.Build.Tasks.CodeAnalysis.dll"), relative, root.Path));

        Assert.Contains("Csc was not invoked", finding.Message, StringComparison.Ordinal);
        Assert.Contains(relative, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RelativeTaskAssemblyPathThatResolvesToThePinFromTheWorkingDirectory_IsABuildPropFinding()
    {
        using CwdRoot root = new();
        string relative = CwdRoot.Relative(root.Pin("Microsoft.Build.Tasks.CodeAnalysis.dll"));

        Finding finding = OneBuildProp(CheckMsBuild(relative, root.Pin("csc.exe"), root.Path));

        Assert.Contains("task assembly", finding.Message, StringComparison.Ordinal);
        Assert.Contains(relative, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AbsolutePinsUnderAWorkingDirectoryRoot_AreCleanSoTheRelativeCasesFailOnlyForBeingRelative()
    {
        using CwdRoot root = new();

        CheckReport report = CheckMsBuild(root.Pin("Microsoft.Build.Tasks.CodeAnalysis.dll"), root.Pin("csc.exe"), root.Path);

        Assert.Equal(CheckStatus.Clean, report.Status);
        Assert.Empty(report.Findings);
    }

    /// <summary>
    /// An MSBuild root under the process's working directory, so a path relative to it has no '..' segment.
    /// </summary>
    private sealed class CwdRoot : IDisposable
    {
        private readonly string _top = System.IO.Path.Combine(Environment.CurrentDirectory, "sy11a-relative-pin-" + Guid.NewGuid().ToString("N"));

        public CwdRoot() => Path = Directory.CreateDirectory(System.IO.Path.Combine(_top, "vs", "MSBuild")).FullName;

        public string Path { get; }

        public string Pin(string fileName) => System.IO.Path.Combine(Path, "Bin", "Roslyn", fileName);

        public static string Relative(string absolute)
        {
            string relative = System.IO.Path.GetRelativePath(Environment.CurrentDirectory, absolute);
            Assert.False(System.IO.Path.IsPathRooted(relative), relative);
            Assert.False(PathHelper.HasUntrustedSpelling(relative), relative);
            Assert.Equal(absolute, System.IO.Path.GetFullPath(relative));
            return relative;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_top, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    // One project with a healthy Csc record (or `task` changed by `adjust`), built for the audit source and the recorded MSBuild root.
    private CheckReport BuildRecorded(CompilerAuditSource source, string? msBuildRoot, Func<BuildEvidenceTask, CompiledProject, BuildEvidenceTask>? adjust = null)
    {
        CompiledProject project = _repo.AddRecorded("App", "net10.0");
        BuildEvidenceTask healthy = _repo.HealthyCsc(project);
        _repo.Evidence = Record([Project(project.ProjectPath!, project.TargetFramework, [adjust is null ? healthy : adjust(healthy, project)])]);
        _repo.AuditSource = source;
        _repo.MsBuildRoot = msBuildRoot;
        return _repo.Build();
    }

    // The msbuild branch fails closed as one SY-WORKSPACE tool problem (exit 2) and no finding.
    private static ToolProblem SingleWorkspaceToolProblem(CheckReport report)
    {
        Assert.Equal(CheckStatus.Error, report.Status);
        Assert.Equal(CheckExitCodes.ToolFailure, report.ExitCode);
        Assert.Empty(report.Findings);
        ToolProblem problem = Assert.Single(report.Problems);
        Assert.Equal("SY-WORKSPACE", problem.Id);
        return problem;
    }

    // The msbuild branch fails closed as a tool problem (exit 2), never as a finding: in profile mode an off-change
    // SY-BUILDPROP finding is a bypass in force that never fails the run.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void MsBuild_WithNoResolvedRoot_IsAToolProblemNotAFinding(string? root)
    {
        CheckReport report = BuildRecorded(CompilerAuditSource.MsBuild, root);

        ToolProblem problem = SingleWorkspaceToolProblem(report);
        Assert.Contains("no MSBuild root", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("dotdot", "contains a '.' or '..' segment")]
    [InlineData("backslash", "contains '\\', which is not a path separator on this platform")]
    public void MsBuild_WithARootOfAnUntrustedSpelling_IsOneToolProblemPerRunWhateverTheProjectCount(string kind, string reason)
    {
        Assert.SkipWhen(kind is "backslash" && OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string unresolvable = kind is "dotdot" ? Path.Combine(Root, "Bin", "..", "..", "evil") : Root + "\\evil";
        CompiledProject first = _repo.AddRecorded("App", "net10.0");
        CompiledProject second = _repo.AddRecorded("Lib", "net10.0");
        _repo.Evidence = Record(
        [
            Project(first.ProjectPath!, first.TargetFramework, [_repo.HealthyCsc(first)]),
            Project(second.ProjectPath!, second.TargetFramework, [_repo.HealthyCsc(second)]),
        ]);
        _repo.AuditSource = CompilerAuditSource.MsBuild;
        _repo.MsBuildRoot = unresolvable;

        CheckReport report = _repo.Build();

        ToolProblem problem = SingleWorkspaceToolProblem(report);
        Assert.Equal($"the MSBuild root '{unresolvable}' {reason}; the compiler trust pin has nothing to compare against", problem.Message);
    }

    // The recorded root is spelled through a link cycle and the compiler is spelled under the same spelling: a fallback to the
    // spelling would make the pin pass, so the unresolvable root must be the tool problem instead.
    [Fact]
    public void MsBuild_WithARootInALinkCycle_IsAToolProblemNotAPassingPin()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        _ = LinkCycle.In(_repo.Outside);
        string cyclic = Path.Combine(_repo.OutsidePath("a"), "MSBuild");
        string compiler = Path.Combine(cyclic, "Bin", "Roslyn", "csc.exe");

        CheckReport report = BuildRecorded(
            CompilerAuditSource.MsBuild,
            cyclic,
            (healthy, project) => healthy with { TaskAssemblyLocation = Path.Combine(cyclic, "Bin", "Roslyn", "Microsoft.Build.Tasks.CodeAnalysis.dll"), CommandLine = compiler + " /noconfig /errorlog:" + project.SarifPath });

        ToolProblem problem = SingleWorkspaceToolProblem(report);
        Assert.Contains("unresolvable MSBuild root", problem.Message, StringComparison.Ordinal);
    }

    // #1221 (#873 re-check): the recorded root is spelled plainly, but it is a link whose target spells a `\` (a name
    // character on Unix). The resolved root is refused like a spelled one: an unresolvable-root tool problem, never a pin
    // that passes under the link spelling.
    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void OnUnix_MsBuild_WithARootLinkWhoseTargetSpellsABackslash_IsAToolProblemNotAPassingPin()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string target = Directory.CreateDirectory(_repo.OutsidePath("vs\\MSBuild")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(target, "Bin", "Roslyn"));
        string link = _repo.OutsidePath("msbuild-link");
        _ = Directory.CreateSymbolicLink(link, target);
        string compiler = Path.Combine(link, "Bin", "Roslyn", "csc.exe");

        CheckReport report = BuildRecorded(
            CompilerAuditSource.MsBuild,
            link,
            (healthy, project) => healthy with { TaskAssemblyLocation = Path.Combine(link, "Bin", "Roslyn", "Microsoft.Build.Tasks.CodeAnalysis.dll"), CommandLine = compiler + " /noconfig /errorlog:" + project.SarifPath });

        ToolProblem problem = SingleWorkspaceToolProblem(report);
        Assert.Equal($"msbuild build resolved an unresolvable MSBuild root '{link}'; the compiler trust pin has nothing to compare against", problem.Message);
    }

    // The dotnet message is part of the 0001 contract: byte-identical to origin/master.
    [Fact]
    public void Dotnet_ACompilerOutsideTheAuditedSdk_KeepsTheMasterMessageByteForByte()
    {
        string elsewhere = _repo.OutsidePath("csc-copy/csc");
        CompiledProject project = _repo.AddRecorded("App", "net10.0");
        BuildEvidenceTask healthy = _repo.HealthyCsc(project);
        _repo.Evidence = Record([Project(project.ProjectPath!, project.TargetFramework, [healthy with { CommandLine = elsewhere + " /noconfig /errorlog:" + project.SarifPath }])]);
        _repo.AuditSource = CompilerAuditSource.Dotnet;

        CheckReport report = _repo.Build();

        string expectedCompiler = Path.GetFullPath(_repo.AuditedRoslyn("bincore", "csc"));
        string expectedDotnet = Path.GetFullPath(Path.Combine(_repo.NetCoreRoot, "dotnet"));
        Finding finding = OneBuildProp(report);
        Assert.Equal(
            $"Csc was not invoked from the audited SDK's Roslyn; the first token is '{elsewhere}', expected '{expectedCompiler}', '{expectedCompiler}.exe', or '{expectedDotnet} exec <csc.dll>'",
            finding.Message);
    }
}
