namespace Sy11a.Gate.Affected;

// A changed line range on the head side of a diff: 1-based, inclusive on both ends.
public sealed record ChangedLineRange(int StartLine, int EndLine);
