namespace Sy11a.Arch.Cli;

// One evaluated, direct ProjectReference item (#1369 S2b: moved out of
// ProjectReferenceReader, the load child's evaluation, so the parent's
// recorded evaluation answers it too): the resolved target path, and the file, line and column of the
// element that declared it (which may be an import such as
// Directory.Build.props).
internal sealed record EvaluatedProjectReference(string TargetPath, string SourceFile, int Line, int Column);
