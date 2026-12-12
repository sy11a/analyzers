namespace Sy11a.Test.Cli;

// Reads the *.asmref.txt files from the graph run dir (one per C# project
// evaluation; a multi-targeted project appears once per target framework).
// Each file is a list of paths: line 1 is the test project's full path,
// further lines are the `%(FullPath)` of every ProjectReference whose
// `ReferenceOutputAssembly` is not `false` (the analyzer / build-order
// references are already filtered out by the targets file). The reader
// takes the union across evaluations so a multi-targeted project gets
// one map entry. The paths are MSBuild `%(FullPath)` values, already
// folded by MSBuild, and PathHelper.NormalizeAbsolute folds `\\` only
// on Windows since #841, so the strings compare ordinally against the
// graph's `DirectReferences` results.
//
// The shape and the reading are the shared sidecar reader's (`SidecarReader`,
// lenient): the evaluations of one project are united and a file that cannot
// be read is skipped, so a project without evidence proves no reference.
internal static class AsmRefReader
{
    public const string FilePattern = "*.asmref.txt";

    public static IReadOnlyDictionary<string, IReadOnlySet<string>> Read(string runDir)
        => SidecarReader.ReadLenient(runDir, FilePattern);
}
