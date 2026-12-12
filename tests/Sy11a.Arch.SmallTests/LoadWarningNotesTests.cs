using Microsoft.CodeAnalysis;
using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// #1355: <see cref="CheckReportBuilder.AppendWarningNotes"/> turns each workspace warning into an
/// <c>SY-LOAD-WARN</c> note. A warning Roslyn raised for one project (a <c>ProjectDiagnostic</c>) lists that
/// project's name, which <see cref="SolutionLoader.WithProjectNames"/> resolves from the warning's project id; a
/// warning that names no project lists none. The message itself stays as the workspace wrote it.
/// </summary>
public sealed class LoadWarningNotesTests
{
    private const string Unmatched = "Found project reference without a matching metadata reference";

    private static List<Finding> NotesOf(params LoadDiagnostic[] warnings)
    {
        List<Finding> findings = [];
        CheckReportBuilder.AppendWarningNotes(findings, warnings);
        return findings;
    }

    // One SY-LOAD-WARN note with the message as written, no path, and the given project (or none).
    private static void AssertNote(Finding note, string message, string? project)
    {
        Assert.Equal(("SY-LOAD-WARN", "note", message, string.Empty), (note.RuleId, note.Level, note.Message, note.Path));
        string[] projects = project is null ? [] : [project];
        Assert.Equal(projects, note.Projects);
    }

    [Fact]
    public void AWarningWithoutAProject_IsANoteWithItsMessageAndNoProject() =>
        AssertNote(Assert.Single(NotesOf(new LoadDiagnostic(LoadDiagnosticKind.Warning, Unmatched))), Unmatched, project: null);

    [Fact]
    public void AWarningWithAProject_IsANoteListingThatProject() =>
        AssertNote(Assert.Single(NotesOf(new LoadDiagnostic(LoadDiagnosticKind.Warning, Unmatched, "Sy11a.Lib"))), Unmatched, "Sy11a.Lib");

    [Fact]
    public void WarningsOfTwoProjects_EachListOnlyTheirOwnProject()
    {
        List<Finding> findings = NotesOf(
            new LoadDiagnostic(LoadDiagnosticKind.Warning, "first", "Sy11a.Lib"),
            new LoadDiagnostic(LoadDiagnosticKind.Warning, "second", "Sy11a.App"));

        Assert.Collection(
            findings,
            first => AssertNote(first, "first", "Sy11a.Lib"),
            second => AssertNote(second, "second", "Sy11a.App"));
    }

    [Fact]
    public void WithProjectNames_NamesTheProjectOfAnIdInTheSolution_AndNoneForANullOrUnknownId()
    {
        using AdhocWorkspace workspace = new();
        ProjectId lib = ProjectId.CreateNewId("Sy11a.Lib");
        Solution solution = workspace.CurrentSolution.AddProject(
            ProjectInfo.Create(lib, VersionStamp.Create(), "Sy11a.Lib", "Sy11a.Lib", LanguageNames.CSharp));

        List<LoadDiagnostic> named =
        [
            .. SolutionLoader.WithProjectNames(
                [
                    (LoadDiagnosticKind.Warning, "of lib", lib),
                    (LoadDiagnosticKind.Failure, "of none", null),
                    (LoadDiagnosticKind.Warning, "of an unknown project", ProjectId.CreateNewId("Gone")),
                ],
                solution),
        ];

        LoadDiagnostic[] expected =
            [
                new LoadDiagnostic(LoadDiagnosticKind.Warning, "of lib", "Sy11a.Lib"),
                new LoadDiagnostic(LoadDiagnosticKind.Failure, "of none"),
                new LoadDiagnostic(LoadDiagnosticKind.Warning, "of an unknown project"),
            ];
        Assert.Equal(expected, named);
    }
}
