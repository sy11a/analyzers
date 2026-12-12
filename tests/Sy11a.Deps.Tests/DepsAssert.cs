namespace Sy11a.Deps.Tests;

/// <summary>
/// The asserts that the run tests of <c>check</c> and <c>host</c> share: an exit code with the run in the message, and a SARIF
/// report that carries a problem.
/// </summary>
internal static class DepsAssert
{
    public static void Exit(DepsRun run, int expected) => Assert.True(run.ExitCode == expected, run.Describe());

    public static void Succeeded(DepsRun run) => Exit(run, 0);

    /// <summary>
    /// The run exited 2 and the report at <paramref name="sarifPath"/> lists <paramref name="problemId"/>; the report is returned.
    /// </summary>
    public static SarifDocument Refused(DepsRun run, string sarifPath, string problemId)
    {
        Exit(run, 2);
        SarifDocument sarif = SarifDocument.Read(sarifPath);
        Assert.Contains(problemId, sarif.ProblemIds, StringComparer.Ordinal);
        return sarif;
    }

    /// <summary>
    /// The run exited 2 and stderr holds the <c>SYV-MIRROR</c> line of the source that starts with <paramref name="what"/>.
    /// </summary>
    public static void MirrorRefused(DepsRun run, string id, string what)
    {
        Exit(run, 2);
        Assert.Contains($"sy11a-deps: SYV-MIRROR: {id}: {what}", run.Error, StringComparison.Ordinal);
    }
}
