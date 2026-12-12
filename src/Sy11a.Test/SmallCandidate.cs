namespace Sy11a.Test;

// One small candidate: a test class in a medium or large project whose
// source-and-helper walk named no symbol from the small tier's banned
// list (R-086, R-022 cumulative). `Path` is repo-relative; `Line` is
// 1-based at the class's first declaration.
internal sealed record SmallCandidate(string ClassName, string Path, int Line, int TestCount);
