namespace Sy11a.Arch.Cli;

// The evaluation of a project the loaded set references but does not
// contain (#1369 S2b): the bounded ProjectReference closure beyond the
// load.
internal sealed record LoadResultOutsideProject(int ProjectFile, LoadResultEvaluation Evaluation);
