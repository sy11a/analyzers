using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// The checks of an Ok load result across its projects (#1369 S2b, plan
// section 1.3): the counts, the warnings (an Ok result carries no
// Failure), each project (LoadResultProjectCheck), unique ids, project
// references to known ids only and with no cycle (Roslyn throws on one;
// the parent names it first), completeness against the projects the
// solution file lists, and the evaluations beyond the loaded set. Any
// failed check throws LoadResultRefusedException.
internal static class LoadResultValidator
{
    public static ValidatedLoadResult Validate(LoadResult result, LoadResultRoots roots, IReadOnlyCollection<string> expectedProjectFiles)
    {
        LoadResultPathTable paths = new(LoadResultText.List(result.Paths, "the path table", LoadResultBounds.MaxPaths), roots.Resolve());
        List<LoadDiagnostic> warnings = Warnings(result.Diagnostics);
        IReadOnlyList<LoadResultProject> raw = LoadResultText.List(result.Projects, "the project list", LoadResultBounds.MaxProjects);

        List<ValidatedProject> projects = [];
        Dictionary<string, RecordedProjectEntry> evaluations = [with(StringComparer.Ordinal)];
        long generatedChars = 0;
        foreach (LoadResultProject project in raw)
        {
            LoadResultProject present = project ?? throw LoadResultRefusedException.Sandbox("a project entry is missing");
            ValidatedProject validated = LoadResultProjectCheck.Project(present, paths, ref generatedChars);
            projects.Add(validated);
            _ = evaluations.TryAdd(ProcessHelpers.NormalizeFullPath(validated.ProjectFile), LoadResultEvaluationCheck.Entry(present.Evaluation, paths, ShownText.Neutralise(validated.Name)));
        }

        LoadResultStructure.Check(projects);
        LoadResultStructure.RequireComplete(projects, expectedProjectFiles);
        AddOutsideEvaluations(result.EvaluatedOutsideLoad, paths, evaluations);
        return ValidatedLoadResult.Create(projects, warnings, new RecordedProjectEvaluation(evaluations));
    }

    private static List<LoadDiagnostic> Warnings(IReadOnlyList<LoadResultDiagnostic>? diagnostics)
    {
        List<LoadDiagnostic> warnings = [];
        foreach (LoadResultDiagnostic diagnostic in LoadResultText.List(diagnostics, "the load diagnostics", LoadResultBounds.MaxDiagnostics))
        {
            if (diagnostic is null || diagnostic.Kind is not LoadDiagnosticKind.Warning)
            {
                throw LoadResultRefusedException.Sandbox("an Ok result carries a load diagnostic that is missing or not a warning");
            }

            warnings.Add(new LoadDiagnostic(
                LoadDiagnosticKind.Warning,
                LoadResultText.Shown(diagnostic.Message, "a load diagnostic message"),
                LoadResultText.OptionalShown(diagnostic.Project, "the project of a load diagnostic")));
        }

        return warnings;
    }

    // The evaluated closure beyond the loaded set: the project files under
    // the repository root, one entry per file; a file the loaded set already
    // holds is refused as a duplicate, so the loaded project's own evaluation
    // is the one answer.
    private static void AddOutsideEvaluations(IReadOnlyList<LoadResultOutsideProject>? outside, LoadResultPathTable paths, Dictionary<string, RecordedProjectEntry> evaluations)
    {
        foreach (LoadResultOutsideProject entry in LoadResultText.List(outside, "the evaluations outside the load", LoadResultBounds.MaxEvaluationEntries))
        {
            LoadResultOutsideProject present = entry ?? throw LoadResultRefusedException.Sandbox("an evaluation outside the load is missing");
            string projectFile = paths.Placed(present.ProjectFile, "a project evaluated outside the load", LoadResultPathScope.Repository, file: false);
            if (!evaluations.TryAdd(ProcessHelpers.NormalizeFullPath(projectFile), LoadResultEvaluationCheck.Entry(present.Evaluation, paths, ShownText.Neutralise(projectFile))))
            {
                throw LoadResultRefusedException.Sandbox($"the project {ShownText.Neutralise(projectFile)} is evaluated twice");
            }
        }
    }
}
