namespace Sy11a.Git.Inputs;

// The read-only git of the gate (case 0010 R-005). Every method reads git
// objects and never changes the repository: there is no method that writes,
// and the implementation refuses a command that would.
//
// A question git answers with "not there" is answered, not thrown:
// CurrentBranchAsync and DefaultBaseRefAsync answer null, the
// pushed-state methods answer false.
//
// A git that failed is thrown: a GitReadException. The caller turns it
// into the SYG-GIT problem (R-011), and the rule that reads the
// repository catches that one type.
internal interface IGitReader
{
    // The reader of a repository: the git CLI of that repository, read-only.
    // The command layer builds the reader here, so that it never names the
    // implementation.
    static IGitReader Create(string repositoryRoot) => new GitCliReader(repositoryRoot);

    // The sha a rev names, or an error when the rev names nothing.
    Task<string> ResolveShaAsync(string rev, CancellationToken ct);

    // The branch HEAD is on, or null when HEAD is detached.
    Task<string?> CurrentBranchAsync(CancellationToken ct);

    // The default branch's remote ref ('origin/master'), or null when the
    // repository has none.
    Task<string?> DefaultBaseRefAsync(CancellationToken ct);

    // Whether the repository declares its default branch (origin/HEAD is
    // set), as opposed to DefaultBaseRefAsync's guess of origin/master or
    // origin/main when it is not.
    Task<bool> DefaultBaseIsDeclaredAsync(CancellationToken ct);

    // The commit the two revs meet in.
    Task<string> MergeBaseAsync(string a, string b, CancellationToken ct);

    // The commits of base..head, oldest first.
    Task<IReadOnlyList<GitCommit>> CommitsAsync(string baseSha, string headSha, CancellationToken ct);

    // The paths base..head changes.
    Task<IReadOnlyList<ChangedPath>> ChangedPathsAsync(string baseSha, string headSha, CancellationToken ct);

    // Whether a remote-tracking ref holds the commit.
    Task<bool> IsCommitPushedAsync(string sha, CancellationToken ct);

    // Whether a remote-tracking ref holds the branch, or the branch has an
    // upstream.
    Task<bool> IsBranchPushedAsync(string branch, CancellationToken ct);

    // The text of a file at a sha, or null when the path names no file
    // there: it is not in the tree, or it is a directory or a submodule.
    Task<string?> ReadFileAtAsync(string sha, string path, CancellationToken ct);

    // Every path tracked at a sha.
    Task<IReadOnlyList<string>> ListFilesAtAsync(string sha, CancellationToken ct);
}
