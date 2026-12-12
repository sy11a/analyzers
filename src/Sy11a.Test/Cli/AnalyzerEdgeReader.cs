namespace Sy11a.Test.Cli;

// Reads the *.anaedge.txt files from the graph run dir (#1196, one per
// project evaluation; a multi-targeted project appears once per target
// framework). Each file is a list of paths: line 1 is the project's full
// path, further lines are the `%(FullPath)` of every ProjectReference a
// `Directory.Build.props` declares as an analyzer or build-order reference
// and no other ProjectReference item of the project names (the targets file
// filters them). The paths are MSBuild `%(FullPath)` values, normalised the
// way the sidecar reader normalises them, so they compare ordinally against
// the graph's references.
//
// The reader feeds a NARROWING of the test selection, so it is stricter than
// the lenient sidecar reading where a lenient read would narrow too much:
// - The evaluations of one project are INTERSECTED, not united: an edge is an
//   analyzer edge only if every evaluation says so (a target framework that
//   references the project for real keeps the edge real).
// - A file that cannot be read, or whose first line is blank, makes the whole
//   read unclear (null): the caller keeps today's selection. An empty file is
//   such a file too (MSBuild always writes line 1).
// - A missing run dir gives an empty map: every project then lacks its
//   evidence, and the caller keeps today's selection.
//
// The shape and the reading are the shared sidecar reader's (`SidecarReader`,
// strict).
internal static class AnalyzerEdgeReader
{
    public const string FilePattern = "*.anaedge.txt";

    public static IReadOnlyDictionary<string, IReadOnlySet<string>>? Read(string runDir)
        => SidecarReader.ReadStrict(runDir, FilePattern);
}
