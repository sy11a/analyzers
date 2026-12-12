using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

public sealed class BuildLoggerTaskTests
{
    private const string CodeAnalysisDll = "/sdk/Roslyn/bincore/Microsoft.Build.Tasks.CodeAnalysis.dll";

    [Fact]
    public void Initialize_AsksTheEventSourceForTaskInputsAndEvaluationData()
    {
        using LoggerHarness harness = new();

        Assert.True(harness.Source.TaskInputsRequested);
        Assert.True(harness.Source.EvaluationPropertiesAndItemsRequested);
    }

    [Fact]
    public void CscInputs_RecordItemsWithMetadataAndScalarsInInvariantForm()
    {
        using LoggerHarness harness = new();
        BuildEventContext context = harness.StartTask("Csc", CodeAnalysisDll);

        harness.Raise(
            MsBuildEvents.TaskInput(
                "Sources",
                new object?[] { new FakeTaskItem("a.cs", ("Link", "x"), ("Nothing", string.Empty)), null, 42, 1.5 }),
            context);
        BuildEvidenceTask task = Assert.Single(Assert.Single(harness.ShutdownAndRead().Projects).Tasks);

        BuildEvidenceTaskParameter input = Assert.Single(task.Inputs);
        Assert.Equal("Sources", input.Name);
        Assert.Equal(["a.cs", "42", "1.5"], [.. input.Items.Select(static i => i.Spec)]);
        Assert.Equal("x", input.Items[0].Metadata["Link"]);
        Assert.Equal(string.Empty, input.Items[0].Metadata["Nothing"]);
        Assert.Empty(input.Items[1].Metadata);
        Assert.Equal(CodeAnalysisDll, task.TaskAssemblyLocation);
    }

    [Fact]
    public void TaskInput_ForATaskTheLoggerDoesNotTrack_IsIgnored()
    {
        using LoggerHarness harness = new();
        _ = harness.StartTask("Csc", CodeAnalysisDll, taskId: 1);

        harness.Raise(MsBuildEvents.TaskInput("Sources", new object[] { "a.cs" }), MsBuildEvents.Context(projectContextId: 1, targetId: 1, taskId: 2));
        harness.Raise(MsBuildEvents.TaskInput("Sources", new object[] { "b.cs" }), context: null);
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(Assert.Single(Assert.Single(record.Projects).Tasks).Inputs);
        Assert.Empty(record.LoggerErrors);
    }

    [Fact]
    public void TaskInput_WithoutItems_RecordsAnEmptyParameter()
    {
        using LoggerHarness harness = new();
        BuildEventContext context = harness.StartTask("Csc", CodeAnalysisDll);

        harness.Raise(MsBuildEvents.TaskInput("Flag", Array.Empty<object>()), context);
        BuildEvidenceTaskParameter input = Assert.Single(Assert.Single(Assert.Single(harness.ShutdownAndRead().Projects).Tasks).Inputs);

        Assert.Equal("Flag", input.Name);
        Assert.Empty(input.Items);
    }

    [Fact]
    public void EditorConfigTask_KeepsOnlyItsThreeKnownParameters()
    {
        using LoggerHarness harness = new();
        BuildEventContext context = harness.StartTask("GenerateMSBuildEditorConfigFileCore", "/sdk/Other.dll");

        foreach (string parameter in new[] { "PropertyItems", "MetadataItems", "FileName", "OutputPath", "Unrelated" })
        {
            harness.Raise(MsBuildEvents.TaskInput(parameter, new object[] { parameter + "-value" }), context);
        }

        BuildEvidenceTask task = Assert.Single(Assert.Single(harness.ShutdownAndRead().Projects).Tasks);

        Assert.Equal(["PropertyItems", "MetadataItems", "FileName"], [.. task.Inputs.Select(static i => i.Name)]);
    }

    [Fact]
    public void UnrelatedTask_IsNotRecorded_AndRaisesNoError()
    {
        using LoggerHarness harness = new();

        _ = harness.StartTask("Copy", string.Empty);
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(Assert.Single(record.Projects).Tasks);
        Assert.Empty(record.LoggerErrors);
    }

    [Fact]
    public void CodeAnalysisTasksOnTheAllowlist_AreDroppedWithoutError_ShortOrFullName()
    {
        using LoggerHarness harness = new();

        _ = harness.StartTask("Microsoft.CodeAnalysis.BuildTasks.MapSourceRoots", CodeAnalysisDll, taskId: 1);
        _ = harness.StartTask("copyrefassembly", CodeAnalysisDll, taskId: 2);
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(Assert.Single(record.Projects).Tasks);
        Assert.Empty(record.LoggerErrors);
    }

    [Fact]
    public void CompilerTaskUnderAnotherName_FailsClosed_NamingTheAssemblyAndProject()
    {
        using LoggerHarness harness = new();

        _ = harness.StartTask("MyCsc", CodeAnalysisDll);
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(Assert.Single(record.Projects).Tasks);
        Assert.Equal(
            [$"task 'MyCsc' from {CodeAnalysisDll} is a compiler task under another name (project '/work/App/App.csproj')"],
            record.LoggerErrors);
    }

    [Fact]
    public void CompilerTaskUnderAnotherName_WithoutContext_NamesNoProject()
    {
        using LoggerHarness harness = new();

        harness.Raise(MsBuildEvents.TaskStarted("Vbc", CodeAnalysisDll), context: null);

        Assert.Equal(
            [$"task 'Vbc' from {CodeAnalysisDll} is a compiler task under another name"],
            harness.ShutdownAndRead().LoggerErrors);
    }

    [Fact]
    public void CompilerTaskUnderAnotherName_InAnUnknownContext_NamesTheContextId()
    {
        using LoggerHarness harness = new();

        harness.Raise(MsBuildEvents.TaskStarted("Vbc", CodeAnalysisDll), MsBuildEvents.Context(projectContextId: 7));

        Assert.Equal(
            [$"task 'Vbc' from {CodeAnalysisDll} is a compiler task under another name (project context id 7)"],
            harness.ShutdownAndRead().LoggerErrors);
    }

    // #1282, opus batch 92985711 minor 3: the task name, the assembly location and the project path are the project's
    // own words; the record keeps them raw, and the reader, their one sink, shows each neutralised once, so a task of
    // the project can forge no line of the report and no escape is doubled.
    [Fact]
    public void CompilerTaskUnderAnotherName_IsRecordedRaw_AndShownNeutralisedOnceByTheReader()
    {
        using LoggerHarness harness = new();

        RaiseTaskInProject(harness, "/work/A\npp`/App.csproj", "CoreCompile", "My\nCsc`", "/sdk/Ro\tslyn\\x/Microsoft.Build.Tasks.CodeAnalysis.dll");

        Assert.Equal(
            ["task 'My\nCsc`' from /sdk/Ro\tslyn\\x/Microsoft.Build.Tasks.CodeAnalysis.dll is a compiler task under another name (project '/work/A\npp`/App.csproj')"],
            harness.ShutdownAndRead().LoggerErrors);
        Assert.Equal(
            [LoggerHarness.Shown("task 'My\\u000ACsc\\u0060' from /sdk/Ro\\u0009slyn\\\\x/Microsoft.Build.Tasks.CodeAnalysis.dll is a compiler task under another name (project '/work/A\\u000App\\u0060/App.csproj')")],
            harness.ShownLoggerErrors());
    }

    // #1282, opus batch 92985711 minor 3: an overlong task name reaches the record whole and raw; the reader shows the
    // first 400 characters of the error, marked as cut, neutralised once: no raw line break of it.
    [Fact]
    public void CompilerTaskUnderAnotherName_WithAnOverlongName_IsRecordedWhole_AndShownCutThenNeutralised()
    {
        using LoggerHarness harness = new();
        string name = string.Concat(Enumerable.Repeat("T\r\n", 2_000));

        harness.Raise(MsBuildEvents.TaskStarted(name, CodeAnalysisDll), context: null);

        string error = Assert.Single(harness.ShutdownAndRead().LoggerErrors);
        Assert.Equal($"task '{name}' from {CodeAnalysisDll} is a compiler task under another name", error);
        string shown = Assert.Single(harness.ShownLoggerErrors());
        Assert.DoesNotContain('\n', shown);
        Assert.DoesNotContain('\r', shown);
        string kept = error[..400].Replace("\r", "\\u000D", StringComparison.Ordinal).Replace("\n", "\\u000A", StringComparison.Ordinal);
        Assert.Equal(LoggerHarness.Shown(kept + " [cut]"), shown);
    }

    [Fact]
    public void Csc_WithoutABuildEventContext_FailsClosed()
    {
        using LoggerHarness harness = new();

        harness.Raise(MsBuildEvents.TaskStarted("Csc", CodeAnalysisDll), context: null);

        Assert.Equal(
            ["task 'Csc' was not recorded: no BuildEventContext was supplied for the task"],
            harness.ShutdownAndRead().LoggerErrors);
    }

    [Fact]
    public void Csc_InAnUnknownProjectContext_FailsClosed()
    {
        using LoggerHarness harness = new();

        harness.Raise(MsBuildEvents.TaskStarted("csc", CodeAnalysisDll), MsBuildEvents.Context(projectContextId: 9));

        Assert.Equal(
            ["task 'Csc' was not recorded: unknown project context (project context id 9)"],
            harness.ShutdownAndRead().LoggerErrors);
    }

    // #1282, opus batch 92985711 minor 3: the unknown-target error names the project and the target; the project path is
    // recorded raw and shown neutralised once by the reader.
    [Theory]
    [InlineData("/work/App/App.csproj", "/work/App/App.csproj")]
    [InlineData("/work/A\npp`\u202E/App.csproj", "/work/A\\u000App\\u0060\\u202E/App.csproj")]
    public void Csc_InAKnownProjectWithoutATarget_FailsClosed_NamingProjectAndTarget(string projectPath, string shownPath)
    {
        using LoggerHarness harness = new();

        RaiseTaskInProject(harness, projectPath, targetName: null, "Csc", CodeAnalysisDll);

        Assert.Equal(
            [$"task 'Csc' was not recorded: unknown target (project context id 1, project '{projectPath}', target id 5)"],
            harness.ShutdownAndRead().LoggerErrors);
        Assert.Equal(
            [LoggerHarness.Shown($"task 'Csc' was not recorded: unknown target (project context id 1, project '{shownPath}', target id 5)")],
            harness.ShownLoggerErrors());
    }

    // Raises the start of the project (project context 1), of the target when one is named (target 5), and of the task
    // (task 3) in it.
    private static void RaiseTaskInProject(LoggerHarness harness, string projectPath, string? targetName, string taskName, string assemblyLocation)
    {
        BuildEventContext context = MsBuildEvents.Context(projectContextId: 1, targetId: 5, taskId: 3);
        harness.Raise(MsBuildEvents.ProjectStarted(projectPath), context);
        if (targetName is not null)
        {
            harness.Raise(MsBuildEvents.TargetStarted(targetName), context);
        }

        harness.Raise(MsBuildEvents.TaskStarted(taskName, assemblyLocation), context);
    }

    [Theory]
    [InlineData("App.metaproj", "metaproj context")]
    [InlineData("App.csproj", "restore context")]
    public void Csc_InAnIgnoredContext_FailsClosed_WithTheIgnoreReason(string projectFile, string reason)
    {
        using LoggerHarness harness = new();
        BuildEventContext context = MsBuildEvents.Context(projectContextId: 4);
        harness.Raise(
            reason is "restore context"
                ? MsBuildEvents.ProjectStarted("/work/" + projectFile, ("MSBuildIsRestoring", "TRUE"))
                : MsBuildEvents.ProjectStarted("/work/" + projectFile),
            context);

        harness.Raise(MsBuildEvents.TaskStarted("Csc", CodeAnalysisDll), context);
        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(record.Projects);
        Assert.Equal([$"task 'Csc' was not recorded: {reason} (project context id 4)"], record.LoggerErrors);
    }

    [Fact]
    public void FinishedTask_IsForgotten_SoLaterInputsAreIgnored()
    {
        using LoggerHarness harness = new();
        BuildEventContext context = harness.StartTask("Csc", CodeAnalysisDll);

        harness.Raise(new TaskFinishedEventArgs(string.Empty, string.Empty, "p.csproj", "p.targets", "Csc", succeeded: true), context);
        harness.Raise(MsBuildEvents.TaskInput("Sources", new object[] { "late.cs" }), context);

        Assert.Empty(Assert.Single(Assert.Single(harness.ShutdownAndRead().Projects).Tasks).Inputs);
    }
}
