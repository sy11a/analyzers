namespace Sy11a.Test.Cli;

// Reads the *.reads.txt files from the graph run dir (one per project
// evaluation; a multi-targeted project appears once per target framework).
// Each file is a list of paths: line 1 is the reading project's full path,
// further lines are the `%(FullPath)` of every repository file the project
// DECLARES it reads as text (the `@(Sy11aTestRepositoryReads)` items of the
// project file, written by `sy11a-test.targets`) and the patterns the
// project declares in the `Sy11aTestRepositoryReadPatterns` property (the
// Include patterns MSBuild expands away in an item list).
//
// The declared reads are the evidence the affected selection widens with: a
// test project that reads a changed file as text must run even when no
// ProjectReference connects it to the changed project (#1233). The evidence
// only ever ADDS a project to a selection, so the reader is the lenient
// mirror of the analyzer-edge reader: the evaluations of one project are
// UNITED (the declaration is the same for every target framework, and a union
// can only widen), a file that cannot be read is skipped (the project then
// proves no read), and a missing run dir gives an empty map.
//
// The paths are MSBuild `%(FullPath)` values, already folded by MSBuild, and
// PathHelper.NormalizeAbsolute folds `\\` only on Windows since #841, so the
// strings compare ordinally against the changed files' paths.
//
// The shape and the reading are the shared sidecar reader's (`SidecarReader`,
// lenient).
internal static class ReadsReader
{
    public const string FilePattern = "*.reads.txt";

    public static IReadOnlyDictionary<string, IReadOnlySet<string>> Read(string runDir)
        => SidecarReader.ReadLenient(runDir, FilePattern);
}
