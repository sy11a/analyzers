using System.Globalization;
using Microsoft.Build.Framework;

namespace Sy11a.Gate.BuildLogger.Tests;

// #1246 ruling 1 (schema v5): every project entry names the files the evaluation that supplied its properties
// imported, read from the structured fields of the import events on every run, each file once.
public sealed class ImportListRecorderTests
{
    private const string AppFile = "/work/App/App.csproj";
    private const string TierProps = "/work/eng/tier.props";
    private const string CSharpTargets = "/sdk/Microsoft.CSharp.targets";
    private const string CodeAnalysisDll = "/sdk/Roslyn/bincore/Microsoft.Build.Tasks.CodeAnalysis.dll";

    // An import event of one evaluation, raised the way MSBuild raises it: outside any project context.
    // The message is MSBuild's own success text unless a row gives one: the sandbox's skip recorder reads every import
    // message under `;skippedImports`, and a text it does not know is a logger error.
    // The importing file is the project file at (4,3) unless a row names another element location (schema v6).
    private static void Import(
        LoggerHarness harness, int evaluationId, string path, bool ignored = false, string? message = null,
        string importingFile = AppFile, int line = 4, int column = 3)
    {
        ProjectImportedEventArgs imported = new(line, column, message ?? string.Create(CultureInfo.InvariantCulture, $"Importing project \"{path}\" into project \"{importingFile}\" at ({line},{column})."))
        {
            ImportedProjectFile = path,
            ImportIgnored = ignored,
            ProjectFile = importingFile,
        };
        harness.Raise(imported, new BuildEventContext(
            submissionId: 1, nodeId: 1, evaluationId, BuildEventContext.InvalidProjectInstanceId,
            BuildEventContext.InvalidProjectContextId, BuildEventContext.InvalidTargetId, BuildEventContext.InvalidTaskId));
    }

    // A project context on `evaluationId` for `targetFramework`, under `parent`, that runs Csc when `compiles`.
    private static BuildEventContext Project(
        LoggerHarness harness, int contextId, int evaluationId, string targetFramework, bool compiles = true, BuildEventContext? parent = null)
    {
        BuildEventContext context = MsBuildEvents.Context(contextId, evaluationId: evaluationId);
        harness.Raise(MsBuildEvents.ProjectStarted(AppFile, parent, ("TargetFramework", targetFramework)), context);
        harness.Raise(MsBuildEvents.TargetStarted("CoreCompile"), context);
        if (compiles)
        {
            harness.Raise(MsBuildEvents.TaskStarted("Csc", CodeAnalysisDll), context);
        }

        return context;
    }

    // The imported paths of an entry, in order.
    private static List<string> Paths(BuildEvidenceProject project) => [.. project.Imports.Select(static i => i.Path)];

    private static BuildEvidenceProject OnlyProject(LoggerHarness harness)
    {
        BuildEvidence record = harness.ShutdownAndRead();
        Assert.Empty(record.LoggerErrors);
        return Assert.Single(record.Projects);
    }

    // L1 and L3: the harness passes no `;skippedImports` (the unsandboxed case), and the successful import is listed.
    [Fact]
    public void ASuccessfulImport_IsListedOnTheEntryOfItsEvaluation_WithoutTheSkippedImportsFlag()
    {
        using LoggerHarness harness = new();
        Import(harness, evaluationId: 1, TierProps);
        _ = Project(harness, contextId: 1, evaluationId: 1, "net10.0");

        Assert.Equal([TierProps], Paths(OnlyProject(harness)));
    }

    // L2: an ignored import (a false condition) is no import, and the sandbox's skip recorder still records it.
    [Fact]
    public void AnIgnoredImport_IsNotListed_AndIsStillASkippedImportUnderTheSkippedImportsFlag()
    {
        using LoggerHarness harness = new(";skippedImports");
        Import(harness, evaluationId: 1, SkippedImportRecorderTests.Hidden, ignored: true,
            message: SkippedImportRecorderTests.SkipText(SkippedImportRecorderTests.Hidden));
        Import(harness, evaluationId: 1, CSharpTargets);
        _ = Project(harness, contextId: 1, evaluationId: 1, "net10.0");

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(record.LoggerErrors);
        Assert.Equal([CSharpTargets], Paths(Assert.Single(record.Projects)));
        Assert.Equal(SkippedImportRecorderTests.Hidden, Assert.Single(record.SkippedImports).Path);
    }

    // L4: one file reported twice by one evaluation is listed once, in the order of its first report.
    [Fact]
    public void TheSameFileReportedTwiceByOneEvaluation_IsListedOnceInFirstReportOrder()
    {
        using LoggerHarness harness = new();
        Import(harness, evaluationId: 1, TierProps);
        Import(harness, evaluationId: 1, CSharpTargets);
        Import(harness, evaluationId: 1, TierProps);
        _ = Project(harness, contextId: 1, evaluationId: 1, "net10.0");

        Assert.Equal([TierProps, CSharpTargets], Paths(OnlyProject(harness)));
    }

    // L4: two target frameworks are two evaluations, and each entry carries its own evaluation's list.
    [Fact]
    public void TwoTargetFrameworks_EachEntryCarriesTheImportsOfItsOwnEvaluation()
    {
        using LoggerHarness harness = new();
        Import(harness, evaluationId: 1, "/work/net10.props");
        Import(harness, evaluationId: 2, "/work/net9.props");
        BuildEventContext net10 = Project(harness, contextId: 1, evaluationId: 1, "net10.0");
        _ = Project(harness, contextId: 2, evaluationId: 2, "net9.0", parent: net10);

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Empty(record.LoggerErrors);
        Assert.Equal(["/work/net10.props"], Paths(Assert.Single(record.Projects, static p => p.TargetFramework is "net10.0")));
        Assert.Equal(["/work/net9.props"], Paths(Assert.Single(record.Projects, static p => p.TargetFramework is "net9.0")));
    }

    // L4: an entry whose contexts ran on two evaluations carries the list of the one whose Csc supplied the properties.
    [Fact]
    public void AnEntryOverTwoEvaluations_CarriesTheImportsOfTheEvaluationThatRanCsc()
    {
        using LoggerHarness harness = new();
        Import(harness, evaluationId: 1, "/work/outer.props");
        Import(harness, evaluationId: 2, TierProps);
        BuildEventContext outer = Project(harness, contextId: 1, evaluationId: 1, "net10.0", compiles: false);
        _ = Project(harness, contextId: 2, evaluationId: 2, "net10.0", parent: outer);

        Assert.Equal([TierProps], Paths(OnlyProject(harness)));
    }

    // Schema v6 (T2b): each entry names the importing file and the line and column of its <Import> element, read from
    // the event's ProjectFile, LineNumber and ColumnNumber; a chained import names the file that imported it, not the
    // project file.
    [Fact]
    public void EachImport_RecordsTheImportingFileAndTheLineAndColumnOfItsImportElement()
    {
        using LoggerHarness harness = new();
        Import(harness, evaluationId: 1, TierProps, importingFile: AppFile, line: 7, column: 5);
        Import(harness, evaluationId: 1, CSharpTargets, importingFile: TierProps, line: 12, column: 9);
        _ = Project(harness, contextId: 1, evaluationId: 1, "net10.0");

        Assert.Equal(
            [new BuildEvidenceImport(TierProps, AppFile, 7, 5), new BuildEvidenceImport(CSharpTargets, TierProps, 12, 9)],
            OnlyProject(harness).Imports);
    }

    // Schema v6: a location MSBuild could not name stays empty and 0, never guessed; the lint's anchor walk falls back.
    [Fact]
    public void AnImportWithNoElementLocation_RecordsAnEmptyImportingFileAndZeroLineAndColumn()
    {
        using LoggerHarness harness = new();
        Import(harness, evaluationId: 1, TierProps, importingFile: null!, line: 0, column: 0);
        _ = Project(harness, contextId: 1, evaluationId: 1, "net10.0");

        Assert.Equal(new BuildEvidenceImport(TierProps, string.Empty, 0, 0), Assert.Single(OnlyProject(harness).Imports));
    }

    // Schema v6: a file reported twice keeps the element location of its first report.
    [Fact]
    public void TheSameFileReportedTwice_KeepsTheElementLocationOfItsFirstReport()
    {
        using LoggerHarness harness = new();
        Import(harness, evaluationId: 1, TierProps, importingFile: AppFile, line: 7, column: 5);
        Import(harness, evaluationId: 1, TierProps, importingFile: "/work/Other.props", line: 2, column: 1);
        _ = Project(harness, contextId: 1, evaluationId: 1, "net10.0");

        Assert.Equal(new BuildEvidenceImport(TierProps, AppFile, 7, 5), Assert.Single(OnlyProject(harness).Imports));
    }

    // L5: past 10,000 imports in one evaluation the list would no longer be whole, so the logger says so once.
    [Fact]
    public void MoreThanTenThousandImportsInOneEvaluation_IsOneLoggerError()
    {
        using LoggerHarness harness = new();
        for (int i = 0; i < 10_002; i++)
        {
            Import(harness, evaluationId: 1, string.Create(CultureInfo.InvariantCulture, $"/work/imports/{i}.props"));
        }

        _ = Project(harness, contextId: 1, evaluationId: 1, "net10.0");

        BuildEvidence record = harness.ShutdownAndRead();

        Assert.Equal(["evaluation 1 imported more than 10000 files; the record cannot list them all"], record.LoggerErrors);
        Assert.Equal(10_000, Assert.Single(record.Projects).Imports.Count);
    }
}
