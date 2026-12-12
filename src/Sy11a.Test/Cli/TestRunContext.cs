namespace Sy11a.Test.Cli;

// The context every project of a run needs: the run root the results live
// under, the repository root, the dotnet to run and the touched test keys
// the flaky finding reads (null in full mode: no flaky test counts as
// touched there).
internal sealed record TestRunContext(
    string RunRoot,
    string RepositoryRoot,
    string DotnetPath,
    IReadOnlySet<string>? TouchedTestKeys);
