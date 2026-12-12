using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// The inputs of an affected run over a change of nothing: no changed line (under a root no git answers for), no deleted
// or touched test, no head project, and no small-tested or built project. Linked into Sy11a.Test.ProcessTests.
internal static class NoChangeInputs
{
    internal static TestChangeAnalysis Analysis() => new([], new HashSet<string>(StringComparer.Ordinal), NoRepositoryRoot.None(), []);

    // The run inputs with the given production projects.
    internal static AffectedRunInputs RunInputs(params string[] production)
    {
        return new AffectedRunInputs(
            Analysis(),
            [],
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(production, StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
    }
}
