namespace Sy11a.Arch.Cli;

// A load result that passed every check of LoadResultReader (#1369 S2b):
// the projects in the child's order, the neutralised load warnings, and the
// recorded evaluation of the loaded projects and their closure.
// LoadResultValidator is the one caller of Create, and SolutionRebuilder
// takes nothing but this type, so the rebuild never sees the raw result.
internal sealed class ValidatedLoadResult
{
    private ValidatedLoadResult(IReadOnlyList<ValidatedProject> projects, IReadOnlyList<LoadDiagnostic> warnings, RecordedProjectEvaluation evaluation)
    {
        Projects = projects;
        Warnings = warnings;
        Evaluation = evaluation;
    }

    public IReadOnlyList<ValidatedProject> Projects { get; }

    public IReadOnlyList<LoadDiagnostic> Warnings { get; }

    public RecordedProjectEvaluation Evaluation { get; }

    internal static ValidatedLoadResult Create(IReadOnlyList<ValidatedProject> projects, IReadOnlyList<LoadDiagnostic> warnings, RecordedProjectEvaluation evaluation)
        => new(projects, warnings, evaluation);
}
