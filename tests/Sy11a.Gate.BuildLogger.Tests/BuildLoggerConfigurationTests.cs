using System.Collections;
using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

// The evidence is keyed by project path, TFM and Configuration; the verdict reads only the outer build's
// configuration, and every other configuration is listed (plan 0001 buildlog-configuration).
public sealed class BuildLoggerConfigurationTests
{
    private const string CodeAnalysisDll = "/sdk/Roslyn/bincore/Microsoft.Build.Tasks.CodeAnalysis.dll";
    private const string AppFile = "/work/App/App.csproj";
    private const string LibFile = "/work/Lib/Lib.csproj";
    private const string Debug = "Debug";
    private const string Release = "Release";
    private const string Net10 = "net10.0";
    private const string Net9 = "net9.0";
    private const string ConfigurationProperty = "Configuration";
    private const string TargetFrameworkProperty = "TargetFramework";
    private const string NoEntryProjectError = "no entry project context; the outer configuration is unknown";

    // Starts a project under `parent` (null is the root of the build); its evaluation id is its context id.
    // The evaluated Configuration (when given) arrives as the evaluation's property; the global one on the project start.
    private static BuildEventContext StartProject(
        LoggerHarness harness,
        string projectFile,
        int contextId,
        string? evaluatedConfiguration,
        BuildEventContext? parent = null,
        string targetFramework = Net10,
        string? globalConfiguration = null)
    {
        BuildEventContext context = MsBuildEvents.Context(contextId, evaluationId: contextId);
        List<(string Name, string Value)> globals = [];
        if (targetFramework.Length > 0)
        {
            globals.Add((TargetFrameworkProperty, targetFramework));
        }

        if (globalConfiguration is not null)
        {
            globals.Add((ConfigurationProperty, globalConfiguration));
        }

        harness.Raise(MsBuildEvents.ProjectStarted(projectFile, parent, [.. globals]), context);
        harness.Raise(MsBuildEvents.TargetStarted("CoreCompile"), context);
        if (evaluatedConfiguration is not null)
        {
            object[] properties = [new DictionaryEntry(ConfigurationProperty, evaluatedConfiguration)];
            harness.Raise(MsBuildEvents.EvaluationFinished(properties, items: null), context);
        }

        return context;
    }

    // A context the logger ignores but walks through: a solution file or a .metaproj.
    private static BuildEventContext StartTraversal(LoggerHarness harness, string file, int contextId, BuildEventContext? parent)
    {
        BuildEventContext context = MsBuildEvents.Context(contextId, evaluationId: contextId);
        harness.Raise(MsBuildEvents.ProjectStarted(file, parent), context);
        return context;
    }

    // Runs one Csc task in `project`; returns the task's own context, which diagnostics are raised on.
    private static BuildEventContext RunCsc(LoggerHarness harness, BuildEventContext project, int taskId = 1)
    {
        BuildEventContext task = MsBuildEvents.Context(project.ProjectContextId, project.TargetId, taskId, project.EvaluationId);
        harness.Raise(MsBuildEvents.TaskStarted("Csc", CodeAnalysisDll), task);
        return task;
    }

    private static string DifferentEvaluationsError(string configuration)
        => $"project '{LibFile}' ran Csc under 2 different evaluation ids (2, 3); evidence is ambiguous (target framework '{Net10}', configuration '{configuration}')";

    private static string RepeatedCscError(string configuration)
        => $"project '{LibFile}' ran Csc 2 times for target framework '{Net10}', configuration '{configuration}'; evidence is ambiguous";

    [Fact]
    public void DebugAndReleaseSibling_KeepsTheOuterRowClean_AndListsTheReleaseRow()
    {
        using LoggerHarness harness = new();
        BuildEventContext app = StartProject(harness, AppFile, contextId: 1, Debug);
        _ = RunCsc(harness, app);
        BuildEventContext libDebug = StartProject(harness, LibFile, contextId: 2, Debug, app);
        BuildEventContext libDebugTask = RunCsc(harness, libDebug);
        BuildEventContext libRelease = StartProject(harness, LibFile, contextId: 3, Release, app);
        BuildEventContext libReleaseTask = RunCsc(harness, libRelease);
        harness.Raise(MsBuildEvents.Warning("CA1822", "/work/Lib/A.cs", 1, 1, "debug"), libDebugTask);
        harness.Raise(MsBuildEvents.Warning("CA1014", "/work/Lib/A.cs", 3, 7, "release"), libReleaseTask);
        harness.Raise(MsBuildEvents.Warning("CA2000", "/work/Lib/A.cs", 5, 1, "unattributed"), context: null);

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(record.LoggerErrors);
        Assert.Equal(Debug, record.OuterConfiguration);
        Assert.Equal([AppFile, LibFile], [.. record.Projects.Select(static p => p.ProjectPath)]);
        Assert.Equal([1, 1], [.. record.Projects.Select(static p => p.Tasks.Count)]);
        BuildEvidenceOtherConfiguration other = Assert.Single(record.OtherConfigurations);
        Assert.Equal((LibFile, Release, true), (other.ProjectPath, other.Configuration, other.Compiled));
        Assert.Equal([Net10], other.TargetFrameworks);
        Assert.Equal(
            [("CA1822", Debug), ("CA1014", Release), ("CA2000", string.Empty)],
            [.. record.Diagnostics.Select(static d => (d.Code, d.Configuration))]);
    }

    [Fact]
    public void ReleaseContextWithoutCsc_IsListedAsNotCompiled()
    {
        using LoggerHarness harness = new();
        BuildEventContext app = StartProject(harness, AppFile, contextId: 1, Debug);
        _ = RunCsc(harness, app);
        _ = StartProject(harness, LibFile, contextId: 2, Release, app);

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(record.LoggerErrors);
        BuildEvidenceOtherConfiguration other = Assert.Single(record.OtherConfigurations);
        Assert.Equal((LibFile, Release, false), (other.ProjectPath, other.Configuration, other.Compiled));
        Assert.Equal(AppFile, Assert.Single(record.Projects).ProjectPath);
    }

    [Fact]
    public void OtherConfigurationOfSeveralTargetFrameworks_IsOneRowWithTheSortedTargetFrameworks()
    {
        using LoggerHarness harness = new();
        BuildEventContext app = StartProject(harness, AppFile, contextId: 1, Debug);
        _ = RunCsc(harness, app);
        _ = RunCsc(harness, StartProject(harness, LibFile, contextId: 2, Release, app, Net9));
        _ = RunCsc(harness, StartProject(harness, LibFile, contextId: 3, Release, app, Net10));

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(record.LoggerErrors);
        BuildEvidenceOtherConfiguration other = Assert.Single(record.OtherConfigurations);
        Assert.Equal([Net10, Net9], other.TargetFrameworks);
        Assert.True(other.Compiled);
    }

    // Same path, TFM and configuration under two evaluations: the lint cannot tell which compile it is looking at (SY-BUILDLOG, exit 2).
    [Theory]
    [InlineData(Debug)]
    [InlineData(Release)]
    public void SameConfigurationCscUnderTwoEvaluations_FailsClosed(string configuration)
    {
        using LoggerHarness harness = new();
        BuildEventContext app = StartProject(harness, AppFile, contextId: 1, Debug);
        _ = RunCsc(harness, app);
        _ = RunCsc(harness, StartProject(harness, LibFile, contextId: 2, configuration, app));
        _ = RunCsc(harness, StartProject(harness, LibFile, contextId: 3, configuration, app));

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal([DifferentEvaluationsError(configuration)], record.LoggerErrors);
    }

    [Theory]
    [InlineData(Debug)]
    [InlineData(Release)]
    public void TwoCscInOneEvaluation_FailsClosed(string configuration)
    {
        using LoggerHarness harness = new();
        BuildEventContext app = StartProject(harness, AppFile, contextId: 1, Debug);
        _ = RunCsc(harness, app);
        BuildEventContext lib = StartProject(harness, LibFile, contextId: 2, configuration, app);
        _ = RunCsc(harness, lib, taskId: 1);
        _ = RunCsc(harness, lib, taskId: 2);

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal([RepeatedCscError(configuration)], record.LoggerErrors);
    }

    // The outer configuration has no Csc: its row stays in Projects without a task, so the lint reports SY-NOTBUILT (exit 2).
    [Fact]
    public void NoCscForTheOuterConfiguration_LeavesTheOuterRowTaskless_AndListsTheReleaseCompile()
    {
        using LoggerHarness harness = new();
        BuildEventContext appDebug = StartProject(harness, AppFile, contextId: 1, Debug);
        BuildEventContext appRelease = StartProject(harness, AppFile, contextId: 2, Release, appDebug);
        _ = RunCsc(harness, appRelease);

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(record.LoggerErrors);
        Assert.Equal(Debug, record.OuterConfiguration);
        BuildEvidenceProject project = Assert.Single(record.Projects);
        Assert.Equal(AppFile, project.ProjectPath);
        Assert.Empty(project.Tasks);
        BuildEvidenceOtherConfiguration other = Assert.Single(record.OtherConfigurations);
        Assert.Equal((AppFile, Release, true), (other.ProjectPath, other.Configuration, other.Compiled));
    }

    [Fact]
    public void SolutionRoot_ResolvesTheOuterConfigurationThroughTheSolutionAndMetaprojContexts()
    {
        using LoggerHarness harness = new();
        BuildEventContext solution = StartTraversal(harness, "/work/App.slnx", contextId: 1, parent: null);
        BuildEventContext metaproj = StartTraversal(harness, "/work/App.slnx.metaproj", contextId: 2, solution);
        BuildEventContext app = StartProject(harness, AppFile, contextId: 3, evaluatedConfiguration: null, metaproj, globalConfiguration: Debug);
        _ = RunCsc(harness, app);

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(record.LoggerErrors);
        Assert.Equal(Debug, record.OuterConfiguration);
        Assert.Equal(AppFile, Assert.Single(record.Projects).ProjectPath);
        Assert.Empty(record.OtherConfigurations);
    }

    [Fact]
    public void SolutionThatMapsAProjectToAnotherConfiguration_FailsClosedAsAmbiguous()
    {
        using LoggerHarness harness = new();
        BuildEventContext solution = StartTraversal(harness, "/work/App.slnx", contextId: 1, parent: null);
        BuildEventContext metaproj = StartTraversal(harness, "/work/App.slnx.metaproj", contextId: 2, solution);
        _ = RunCsc(harness, StartProject(harness, AppFile, contextId: 3, Debug, metaproj));
        _ = RunCsc(harness, StartProject(harness, LibFile, contextId: 4, Release, metaproj));

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(
            ["the outer build ran under 2 configurations ('Debug', 'Release'); the outer configuration is ambiguous"],
            record.LoggerErrors);
    }

    [Fact]
    public void CscInASolutionContext_FailsClosed_WithTheSolutionReason()
    {
        using LoggerHarness harness = new();
        BuildEventContext solution = StartTraversal(harness, "/work/App.slnx", contextId: 4, parent: null);

        _ = RunCsc(harness, solution);

        Assert.Equal(
            ["task 'Csc' was not recorded: solution context (project context id 4)"],
            harness.ShutdownAndRead().LoggerErrors);
    }

    [Fact]
    public void ProjectReachedOnlyThroughARestoreRoot_IsNotEntryLevel_AndFailsClosed()
    {
        using LoggerHarness harness = new();
        BuildEventContext restore = MsBuildEvents.Context(projectContextId: 1, evaluationId: 1);
        harness.Raise(MsBuildEvents.ProjectStarted(AppFile, ("MSBuildIsRestoring", "true")), restore);
        _ = RunCsc(harness, StartProject(harness, LibFile, contextId: 2, Debug, restore));

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal([NoEntryProjectError], record.LoggerErrors);
    }

    [Fact]
    public void ContextsWithoutAnEntryLevelOne_FailClosed()
    {
        using LoggerHarness harness = new();
        BuildEventContext neverStarted = MsBuildEvents.Context(projectContextId: 99);
        _ = RunCsc(harness, StartProject(harness, AppFile, contextId: 1, Debug, neverStarted));

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal([NoEntryProjectError], record.LoggerErrors);
    }

    [Fact]
    public void TwoEntryLevelContextsInDifferentConfigurations_FailClosedAsAmbiguous()
    {
        using LoggerHarness harness = new();
        _ = RunCsc(harness, StartProject(harness, AppFile, contextId: 1, Debug));
        _ = RunCsc(harness, StartProject(harness, LibFile, contextId: 2, Release));

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(
            ["the outer build ran under 2 configurations ('Debug', 'Release'); the outer configuration is ambiguous"],
            record.LoggerErrors);
    }

    [Fact]
    public void CrossTargeting_EmptyTargetFrameworkRootAndTheInnerBuild_AreBothInProjects()
    {
        using LoggerHarness harness = new();
        BuildEventContext outer = StartProject(harness, AppFile, contextId: 1, Debug, targetFramework: string.Empty);
        BuildEventContext inner = StartProject(harness, AppFile, contextId: 2, evaluatedConfiguration: null, outer, Net10, globalConfiguration: Debug);
        _ = RunCsc(harness, inner);

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(record.LoggerErrors);
        Assert.Equal(Debug, record.OuterConfiguration);
        Assert.Equal([string.Empty, Net10], [.. record.Projects.Select(static p => p.TargetFramework)]);
        Assert.Empty(record.OtherConfigurations);
    }

    // A context with no evaluated and no global Configuration, under an outer Debug build, is not evidence unless it ran Csc.
    [Fact]
    public void UnresolvedConfigurationContextWithoutCsc_IsNotEvidence()
    {
        using LoggerHarness harness = new();
        BuildEventContext app = StartProject(harness, AppFile, contextId: 1, Debug);
        BuildEventContext appTask = RunCsc(harness, app);
        _ = StartProject(harness, LibFile, contextId: 2, evaluatedConfiguration: null, app);
        harness.Raise(MsBuildEvents.TaskFinished("Csc"), appTask);

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(record.LoggerErrors);
        Assert.Equal(Debug, record.OuterConfiguration);
        Assert.Equal(AppFile, Assert.Single(record.Projects).ProjectPath);
        Assert.Empty(record.OtherConfigurations);
    }

    [Fact]
    public void UnresolvedConfigurationContextThatRanCsc_FailsClosed()
    {
        using LoggerHarness harness = new();
        BuildEventContext app = StartProject(harness, AppFile, contextId: 1, Debug);
        BuildEventContext appTask = RunCsc(harness, app);
        BuildEventContext lib = StartProject(harness, LibFile, contextId: 2, evaluatedConfiguration: null, app);
        BuildEventContext libTask = RunCsc(harness, lib);
        harness.Raise(MsBuildEvents.TaskFinished("Csc"), appTask);
        harness.Raise(MsBuildEvents.TaskFinished("Csc"), libTask);

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(
            [$"project '{LibFile}' ran Csc in a context whose configuration could not be resolved; the compile cannot be attributed"],
            record.LoggerErrors);
    }

    // Evaluated value first (what the compile used), then the Configuration global property, then "".
    [Theory]
    [InlineData(Debug, Release, Debug)]
    [InlineData(null, Release, Release)]
    [InlineData("", Release, Release)]
    [InlineData(null, null, "")]
    public void TheConfiguration_ComesFromTheEvaluationThenTheGlobalPropertyThenEmpty(string? evaluated, string? global, string expected)
    {
        using LoggerHarness harness = new();
        _ = RunCsc(harness, StartProject(harness, AppFile, contextId: 1, evaluated, globalConfiguration: global));

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(record.LoggerErrors);
        Assert.Equal(expected, record.OuterConfiguration);
        Assert.Equal(AppFile, Assert.Single(record.Projects).ProjectPath);
        Assert.Empty(record.OtherConfigurations);
    }
}
