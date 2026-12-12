namespace Sy11a.Arch.Cli;

// One row of the Type 3 advisory list or the `--full` Type 1/2 list; both
// sides listed. `Kind` is jscpd's raw kind, mapped to "Type 1" / "Type 2" at
// render time for the `--full` list.
internal sealed record CloneRow(
    string Kind,
    int Tokens,
    int Lines,
    string FirstRelative,
    int FirstStart,
    int FirstEnd,
    string SecondRelative,
    int SecondStart,
    int SecondEnd);
