namespace Sy11a.Arch.Cli.Load.Child;

// The child's answer for its whole request (#1369 S2b): one Ok load result
// per target in the request's order, or the failure that ended the load (a
// batch fails as one).
internal sealed record ChildLoadOutcome(IReadOnlyList<LoadResult> Results, LoadOutcome.Failed? Failure);
