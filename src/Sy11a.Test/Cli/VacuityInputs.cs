using Sy11a.Gate.Affected;

namespace Sy11a.Test.Cli;

// What the vacuity step (#1120, R-103) needs besides the rows of the run: the checkout it compares, the dotnet
// that builds the base tree, the run's own temp root (the base tree lives below it, never in the checkout),
// the change set (its resolved base commit and changed paths), the project graph (references, to find the test
// projects that reach a touched production project) and the time budget of the step.
internal sealed record VacuityInputs(
    string RepositoryRoot,
    string DotnetPath,
    string TempRoot,
    ChangeSet ChangeSet,
    ProjectGraph Graph,
    TimeSpan Budget);
