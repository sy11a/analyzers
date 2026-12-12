namespace Sy11a.Deps.Inputs;

// One `TargetFramework`/`TargetFrameworks` element of a project or props
// file (case 0011 R-001, plan ruling "Target frameworks without a
// build"): the raw value as written, the file and the line the value is
// written at (`IXmlLineInfo`), and whether the element is conditioned —
// a `Condition` of its own, one on the `PropertyGroup` around it, or a
// `Choose` selecting the group — a condition selects between values,
// and the gate does not guess which side applies. The order is the
// element's place in the file's evaluation order, which of the two
// files and where in it, the position the resolver places it at. The
// last flag is answered for the strays alone (issue #971): whether the
// element sits inside a `Target` or `UsingTask` subtree, where
// everything runs at execution time, after the evaluation that decides
// the frameworks — the evaluated-files walk does not count such a
// stray a mention, while the two-file read still refuses it (review
// 1.4, item 1, kept). Always false for an evaluated declaration, which
// cannot sit under one.
internal sealed record MsBuildTargetFramework(
    string Name,
    string Value,
    string Path,
    int Line,
    bool Conditioned,
    int Order,
    bool UnderTargetOrUsingTask);
