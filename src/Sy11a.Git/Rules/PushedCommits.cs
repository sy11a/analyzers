using Sy11a.Git.Inputs;

namespace Sy11a.Git.Rules;

// Whether a commit is already pushed, and the short name of a commit:
// the two facts every rule needs when it proposes a fix of a commit
// (case 0010 R-060, R-061).
//
// A pushed commit is a shared ref: the fix of a commit that is pushed
// touches a ref the operator owns, so the gate proposes the fix and
// the operator does it.
internal static class PushedCommits
{
    // Whether the commit is pushed: the reader of Git asks the refs.
    //
    // A run without a reader of Git has nothing to ask, so the commit
    // is taken for pushed: the gate does not touch a shared ref it
    // cannot see.
    //
    // A reader that fails is a reader that knows nothing, so the
    // commit is taken for pushed for the same reason. A cancellation
    // is not a failure of the reader: it goes on.
    public static async Task<bool> IsPushedAsync(
        RunContext context,
        string sha,
        CancellationToken ct)
    {
        IGitReader? git = context.Git;
        if (git is null)
        {
            return true;
        }

        try
        {
            return await git.IsCommitPushedAsync(sha, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return true;
        }
    }

    // The short name of a commit: the seven first characters of its
    // hash, or the hash itself when it is shorter than that.
    public static string ShortSha(string sha)
        => sha.Length <= 7 ? sha : sha[..7];
}
