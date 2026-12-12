namespace Sy11a.Deps.Inputs;

// The answer of resolving a repository's default branch ref (case 0011
// R-063): the remote ref name the head is read at —
// `refs/remotes/origin/<branch>` — the object id the remote's own
// `ls-remote` answer named for HEAD (R-063 as amended, PR #1020: the
// document carries both ids, so a stale local tracking ref is
// visible), the lines naming what the answer could not tell — the
// remote's own object id when the remote did not answer — or the
// problem that withheld the ref, the reader's own words, which the
// caller reports under SYV-TFM. A record, because the answer is data
// with value equality.
internal sealed record RemoteHeadResult(
    string? Ref,
    string? Problem,
    string? RemoteObjectId = null,
    IReadOnlyList<string>? NotChecked = null)
{
    // The ref that would not resolve: git's own words, or the reader's.
    public static RemoteHeadResult Refused(string problem) => new(Ref: null, problem);

    // The resolved remote ref of the default branch, with the object
    // id the remote named for it — null when the remote named none —
    // and the lines naming what was not checked.
    public static RemoteHeadResult Resolved(
        string refName,
        string? remoteObjectId = null,
        IReadOnlyList<string>? notChecked = null)
        => new(refName, Problem: null, remoteObjectId, notChecked);

    // The lines naming what the answer could not tell: none for an
    // answer that told everything.
    public IReadOnlyList<string> NotCheckedLines => NotChecked ?? [];

    public bool HasProblem => Problem is not null;
}
