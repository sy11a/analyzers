namespace Sy11a.Gate.GitProcess;

// #961: the answer of SandboxProgramTrust.Resolve for every program it guards
// (the build sandbox's bwrap, docker and tar #979, git and gh #1042) — the full path of a
// program whose ownership check passed (the same path
// GitExecutable.ResolveProgram answered, the one the caller starts), or
// the message naming the path and the exact condition that refused it.
// Exactly one of the two is non-null; both null is "found on no trusted
// PATH entry", the answer #951's callers already report with their own
// not-found conditions and ids, unchanged.
public readonly record struct SandboxProgramResolution(string? Path, string? Refused);
