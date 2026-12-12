using System.Collections;
using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

// Diagnostics keep the task name and configuration of the task that raised them after the task, the project
// and the build have finished: the events arrive in the order MSBuild really sends them.
public sealed class BuildLoggerDiagnosticTaskNameTests
{
    private const string CodeAnalysisDll = "/sdk/Roslyn/bincore/Microsoft.Build.Tasks.CodeAnalysis.dll";
    private const string AppFile = "/work/App/App.csproj";
    private const string Csc = "Csc";
    private const string Debug = "Debug";
    private const string Net10 = "net10.0";
    private const string ConfigurationProperty = "Configuration";
    private const string TargetFrameworkProperty = "TargetFramework";
    private const string WarningCode = "CA1822";

    private static readonly BuildEventContext _project = MsBuildEvents.Context(projectContextId: 1);

    private static void StartCscTask(LoggerHarness harness)
    {
        harness.Raise(MsBuildEvents.ProjectStarted(AppFile, (TargetFrameworkProperty, Net10)), _project);
        harness.Raise(MsBuildEvents.TargetStarted("CoreCompile"), _project);
        harness.Raise(MsBuildEvents.TaskStarted(Csc, CodeAnalysisDll), _project);
    }

    private static void RaiseEvaluation(LoggerHarness harness)
    {
        object[] properties = [new DictionaryEntry(ConfigurationProperty, Debug)];
        harness.Raise(MsBuildEvents.EvaluationFinished(properties, items: null), _project);
    }

    private static void RaiseWarning(LoggerHarness harness)
        => harness.Raise(MsBuildEvents.Warning(WarningCode, "/work/App/A.cs", 1, 1, "warned"), _project);

    private static void FinishBuild(LoggerHarness harness)
    {
        harness.Raise(MsBuildEvents.TaskFinished(Csc), _project);
        harness.Raise(MsBuildEvents.ProjectFinished(AppFile), _project);
        harness.Raise(MsBuildEvents.BuildFinished(), context: null);
    }

    private static void AssertAttributed(BuildEvidence record)
    {
        Assert.Empty(record.LoggerErrors);
        BuildEvidenceDiagnostic diagnostic = Assert.Single(record.Diagnostics);
        Assert.Equal(WarningCode, diagnostic.Code);
        Assert.Equal(Csc, diagnostic.TaskName);
        Assert.Equal(AppFile, diagnostic.ProjectPath);
        Assert.Equal(Net10, diagnostic.TargetFramework);
        Assert.Equal(Debug, diagnostic.Configuration);
    }

    [Fact]
    public void WarningInTheCscTask_KeepsTheTaskNameAfterTaskFinished()
    {
        using LoggerHarness harness = new();
        StartCscTask(harness);
        RaiseEvaluation(harness);
        RaiseWarning(harness);
        FinishBuild(harness);

        AssertAttributed(harness.ShutdownAndRead());
    }

    // The evaluation can be logged after the task's warning; the configuration is still the evaluated value.
    [Fact]
    public void EvaluationFinishedAfterTheWarning_StillResolvesTheConfiguration()
    {
        using LoggerHarness harness = new();
        StartCscTask(harness);
        RaiseWarning(harness);
        RaiseEvaluation(harness);
        FinishBuild(harness);

        AssertAttributed(harness.ShutdownAndRead());
    }
}
