namespace Sy11a.Arch.Cli;

// The load result, schema v1 (#1369 S2b): what the sandboxed load child
// hands the parent - the projects of the loaded solution as plain data
// (paths, options, the generators' output, the recorded evaluation), so
// the parent can rebuild the same Roslyn Solution without running any
// repository code. Every path below is an index into Paths, the string
// table: a ref pack alone names about 170 metadata references per project.
//
// Everything in it is untrusted: repository code ran in the child's
// process and can write any bytes to the file. LoadResultReader is the
// only way in, and SolutionRebuilder takes only what it validated.
internal sealed record LoadResult(
    int Schema,
    string Nonce,
    LoadResultStatus Status,
    LoadResultFailure? Failure,
    IReadOnlyList<string> Paths,
    IReadOnlyList<LoadResultDiagnostic> Diagnostics,
    IReadOnlyList<LoadResultProject> Projects,
    IReadOnlyList<LoadResultOutsideProject> EvaluatedOutsideLoad)
{
    // The one schema the reader accepts; any other is refused, never
    // read on a best-effort basis.
    public const int CurrentSchema = 1;
}
