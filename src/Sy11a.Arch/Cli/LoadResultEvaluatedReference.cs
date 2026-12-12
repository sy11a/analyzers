namespace Sy11a.Arch.Cli;

// One direct ProjectReference item (#1369 S2b): the resolved target and the
// declaring file (path-table indices), and the element's line and column.
internal sealed record LoadResultEvaluatedReference(int Target, int SourceFile, int Line, int Column);
