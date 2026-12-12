namespace Sy11a.Git.Rules;

// The points of a change's life where the gate runs (case 0010 R-010): before
// the push, before the pull request is created, in the local CI on the pull
// request's head, and at the merge.
//
// The rules see this point and not the command layer's own: the command
// layer maps its run point onto this one, so the rules never depend on it.
internal enum GatePoint
{
    PrePush,
    PreCreate,
    LocalCi,
    Merge,
}
