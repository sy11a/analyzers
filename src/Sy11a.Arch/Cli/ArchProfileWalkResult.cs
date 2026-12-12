using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.Cli;

// The walk's output: the SYA0001 / SYA0002 / SYA0005 / SYA1001 / SYA1002
// findings, the symbol-wide metric findings (SYA0101 / SYA0107 failing,
// SYA0102 / SYA0103 / SYA0104 nearby), and every problem the walk
// produced (SY-NOTBUILT from a CS error in a changed file's head tree,
// SY-LOAD from the R-054 project reference pass when MSBuild could not
// evaluate a project or a `Directory.Build.*` file). The symbol-wide
// findings are judged on the symbol as a whole (R-012): the report
// builder adds them to failing / nearby without the line test. The
// report builder turns this into a profile report (R-011 / R-005); any
// problem here means status "error" and exit 2.
internal sealed record ArchProfileWalkResult(
    IReadOnlyList<ProfileFinding> Findings,
    IReadOnlyList<ProfileFinding> SymbolWideFailing,
    IReadOnlyList<ProfileFinding> SymbolWideNearby,
    IReadOnlyList<ProfileProblem> Problems);
