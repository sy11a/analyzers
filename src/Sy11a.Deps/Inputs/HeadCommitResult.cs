using System.Diagnostics.CodeAnalysis;

namespace Sy11a.Deps.Inputs;

// The answer of reading one run's head (case 0011 R-062): the head
// itself — the commit resolved and its tree listed — or the git
// problem that withheld it, the reader's own words. The command layer
// names no git exception (the manifest's edge is one way, DepsCli
// reads git only through DepsInputs), so the refusal crosses the
// boundary as data the caller reports under SYV-TFM.
internal sealed record HeadCommitResult(string? Problem, HeadCommit? Head)
{
    // The head that was not read: git's own words about the commit or
    // the listing.
    public static HeadCommitResult Refused(string problem) => new(problem, Head: null);

    // The head that was read: the commit and its one listing.
    public static HeadCommitResult Read(HeadCommit head) => new(Problem: null, Head: head);

    // The mark of a refusal; a head that was read carries no problem.
    [MemberNotNullWhen(true, nameof(Problem))]
    [MemberNotNullWhen(false, nameof(Head))]
    public bool HasProblem => Problem is not null;
}
