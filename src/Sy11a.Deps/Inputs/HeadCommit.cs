using Sy11a.Gate.GitProcess;

namespace Sy11a.Deps.Inputs;

// The head of one run as git objects (case 0011 R-062): the revision's
// commit resolved once and its tree listed once, and both shared by
// every read the run makes of the head — the projects walk
// (`HeadProjects`) and the settings view (the shared
// `HeadTreeSettingsRepository`, decision 0010: the file that governs
// the check is the file of the commit under check). A git that fails is
// the answer's problem, the reader's own words, and the caller turns it
// into the one problem of a run that read nothing.
internal sealed record HeadCommit(string Root, string CommitOid, IReadOnlyList<GitTreeEntry> Entries)
{
    // The tree of the one listing, built at once per run and shared by
    // every read the run makes of the head: the projects walk and the
    // settings view walk the same index, not a copy of their own.
    public HeadTree Tree { get; } = new(Entries);

    // The head a revision names: the commit resolved to its full object
    // id, then that commit's tree listed whole. Both reads are
    // `GitObjects`' own, so a revision that names no commit, a listing
    // that will not parse and a listing past the cap are all the
    // answer's problem, on the reader's own words — never an answer
    // the gate would have to guess with.
    public static async Task<HeadCommitResult> ReadAsync(string root, string revision, CancellationToken ct)
    {
        try
        {
            string commit = await GitObjects.ResolveCommitAsync(root, revision, ct).ConfigureAwait(false);
            IReadOnlyList<GitTreeEntry> entries = await GitObjects
                .ListTreeAsync(root, commit, TreeListingRules.ListingCapBytes, ct)
                .ConfigureAwait(false);

            // The listing is checked whole before anything walks it:
            // a path past either cap is the run's one SYV-TFM
            // problem, for the indexes below it would grow with the
            // square of that path.
            string? hostile = TreeListingRules.HostilePathOf(entries, "the head tree");
            return hostile is { } problem
                ? HeadCommitResult.Refused(problem)
                : HeadCommitResult.Read(new HeadCommit(root, commit, entries));
        }
        catch (GitReadException ex)
        {
            // The commit would not resolve or the listing would not
            // read: the head was not read at all, and the caller fails
            // closed on git's own words.
            return HeadCommitResult.Refused(ex.Message);
        }
    }
}
