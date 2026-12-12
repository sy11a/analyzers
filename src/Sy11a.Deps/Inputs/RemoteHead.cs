using System.Globalization;

namespace Sy11a.Deps.Inputs;

// The default branch's remote ref of one repository (case 0011
// R-063), resolved without a checkout: the local
// `refs/remotes/origin/HEAD` symref names the ref that is read — the
// repository's own state — and the remote is asked for its own answer
// in any case, by the one `git ls-remote --symref origin HEAD` the
// scan makes per remote (the only network it does beyond the mirror),
// so the document carries the object id the remote named for HEAD
// beside the one the local ref resolved to (R-063 as amended, PR
// #1020). Neither answering is a refusal of the scan: the scan fails
// closed on that repository, it never guesses a branch. The accepted
// behaviour is pinned here: a remote ahead of the local tracking ref
// does not change what is read — the local tracking ref is the
// repository's state, and a stale one under-reports the fleet.
// What the remote's own answer adds is the object id it named for
// HEAD: the line of that answer that names HEAD itself, which used to
// be thrown away.
// The document carries it beside the local ref and the object id that
// ref resolved to, so the divergence is visible in the report instead
// of silent; a remote that does not answer leaves that id unknown, and
// the document says so in its not-checked lines.
internal static class RemoteHead
{
    // The prefix of the local symref and of the ref name it resolves
    // to; the prefix of the remote branch namespace the symref's
    // target comes from.
    private const string TrackingPrefix = "refs/remotes/origin/";
    private const string RemoteBranchPrefix = "refs/heads/";

    // The deadline of the one network read: the corpus fetch of the
    // catalog gate waits two minutes for its remotes, and the scan's
    // read is a smaller question of the same remotes.
    private static readonly TimeSpan _lsRemoteDeadline = TimeSpan.FromSeconds(120);

    // The ref the repository's default branch lives at locally, and the
    // object id the remote's own answer named for HEAD. The local
    // symref is read first — one local command, no network — and it is
    // the ref that is read: the head read that follows reads the
    // repository's own objects, and a branch the repository does not
    // carry is the head read's refusal, not this one's guess at
    // another ref. The remote is asked in any case, over the one
    // bounded https call the scan makes per remote: the document
    // carries the remote's own id beside the one the local ref
    // resolved to, so a stale local tracking ref is visible in the
    // report. A remote that does not answer leaves that id unknown,
    // and the answer says so in its not-checked lines.
    public static async Task<RemoteHeadResult> ResolveAsync(string checkout, CancellationToken ct)
    {
        GitResult local = await GitRunner
            .RunAsync(checkout, ["symbolic-ref", TrackingPrefix + "HEAD"], allowFetch: false, deadline: null, ct)
            .ConfigureAwait(false);
        string? tracked = local.ExitCode is 0 ? TrackingRef(local.StandardOutput) : null;

        GitResult remote = await GitRunner
            .RunAsync(checkout, ["ls-remote", "--symref", "origin", "HEAD"], allowFetch: true, _lsRemoteDeadline, ct)
            .ConfigureAwait(false);
        bool answered = remote.ExitCode is 0;
        string? remoteId = answered ? RemoteObjectId(remote.StandardOutput) : null;

        // The ref that is read: the local tracking ref the symref named,
        // else the tracking ref of the branch the remote's own answer
        // named. The local one wins: it is the repository's own state,
        // and the head read that follows reads the repository's objects.
        string? refName = tracked;
        if (refName is null && answered && RemoteBranch(remote.StandardOutput) is { } branch)
        {
            refName = TrackingPrefix + branch;
        }

        if (refName is null)
        {
            // The refusal names what the remote said: a remote that
            // did not answer at all is named by git's own words, and a
            // remote that answered but named no legal branch says so
            // — the exit code of a call that succeeded says nothing
            // about the branch it did not name.
            string reason = answered
                ? "origin's HEAD names no branch" + Answer(remote)
                : "origin did not answer one" + Words(remote);
            return RemoteHeadResult.Refused(
                "the default branch's remote ref could not be resolved: the repository carries no refs/remotes/origin/HEAD symref and "
                + reason);
        }

        // The remote's own object id is what it answered, and its
        // silence is noted: the document says what it could not check.
        return remoteId is null
            ? RemoteHeadResult.Resolved(refName, notChecked: [RemoteSilent(remote)])
            : RemoteHeadResult.Resolved(refName, remoteId);
    }

    // The not-checked line of a remote that did not name its own object
    // id: the ref that is read was named, but the id the remote would
    // have named is unknown, and the document says so.
    private static string RemoteSilent(GitResult remote)
    {
        if (remote.ExitCode is 0)
        {
            return "the remote's own object id is unknown: origin named none for HEAD";
        }

        return "the remote's own object id is unknown: origin did not answer ls-remote --symref origin HEAD"
            + Words(remote);
    }

    // Git's own words about the remote that did not answer, in the
    // message that names it: the stderr of the call, with the
    // credentials of the url it quotes removed — the message goes into
    // the document, and a credential must not reach it. A git that
    // answered nothing at all is named by its exit code.
    private static string Words(GitResult remote)
    {
        string reason = Reason(remote);
        return reason.Length > 0
            ? $" ({reason})"
            : $" (git exited with {remote.ExitCode.ToString(CultureInfo.InvariantCulture)})";
    }

    // The words of a call that answered: the stderr of it, with the
    // credentials of the url it quotes removed. A git that wrote
    // nothing is not named again — what it wrote is all it has to say,
    // and the exit code of a call that succeeded says nothing about
    // the branch it did not name.
    private static string Answer(GitResult remote)
    {
        string reason = Reason(remote);
        return reason.Length > 0 ? $" ({reason})" : string.Empty;
    }

    // The stderr of a call, trimmed, with the credentials of the url
    // it quotes removed: the message goes into the document, and a
    // credential must not reach it.
    private static string Reason(GitResult remote)
        => RemoteIdentity.StripCredentials(remote.StandardError.Trim());

    // The object id the remote's own answer named for HEAD: the line
    // of the `--symref` output that names HEAD itself
    // (`<object id>\tHEAD`) — the first line that is not a symref
    // line and whose ref name after the tab is exactly HEAD. A remote
    // whose HEAD is detached answers that line alone, and it is still
    // the answer; a ref whose name merely ends in HEAD — the `*/HEAD`
    // ref of a server that carries one — is not it, and the first
    // such line is the one that counts. A remote that answers no such
    // line, or one whose id is not an object id, answers none: the
    // id reaches the document, so nothing but an object id may be
    // written there.
    private static string? RemoteObjectId(string output)
    {
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length is 0 || line.StartsWith("ref: ", StringComparison.Ordinal))
            {
                continue;
            }

            int tab = line.IndexOf('\t', StringComparison.Ordinal);
            if (tab < 0 || !string.Equals(line[(tab + 1)..], "HEAD", StringComparison.Ordinal))
            {
                continue;
            }

            string id = line[..tab];
            return IsObjectId(id) ? id : null;
        }

        return null;
    }

    // Whether a text is an object id: hexadecimal, and of the length
    // git writes — forty for sha1, sixty-four for sha256 — and nothing
    // else.
    private static bool IsObjectId(string text)
    {
        if (text.Length is not (40 or 64))
        {
            return false;
        }

        foreach (char character in text)
        {
            if (!Uri.IsHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    // The local symref's answer: the one line it prints, when it is a
    // tracking ref under origin of a legal branch name. A git that
    // answers anything else — a dangling symref among them — is not
    // read further here; the head read that follows fails closed on
    // whatever this read passed on only when this read passed a ref,
    // and a shape this reader does not know is its refusal.
    private static string? TrackingRef(string output)
    {
        string line = FirstLine(output);
        return line.StartsWith(TrackingPrefix, StringComparison.Ordinal) && IsLegalBranch(Body(line, TrackingPrefix))
            ? line
            : null;
    }

    // The remote's symref line, `ref: refs/heads/<branch>\tHEAD`: the
    // branch the remote's HEAD points at, when the answer carries one
    // in the legal shape. A remote HEAD that points at no branch — a
    // detached HEAD — answers none, and a remote that answers nothing
    // or fails answers none.
    private static string? RemoteBranch(string output)
    {
        string line = FirstLine(output);
        if (!line.StartsWith("ref: ", StringComparison.Ordinal) || !line.EndsWith("\tHEAD", StringComparison.Ordinal))
        {
            return null;
        }

        string target = line["ref: ".Length..^"\tHEAD".Length];
        return target.StartsWith(RemoteBranchPrefix, StringComparison.Ordinal)
            && IsLegalBranch(Body(target, RemoteBranchPrefix))
            ? Body(target, RemoteBranchPrefix)
            : null;
    }

    // The branch name under a ref prefix, ordinal and exact.
    private static string Body(string refName, string prefix) => refName[prefix.Length..];

    // The first line of git's answer, trimmed: the reads here are
    // one-line answers, and whatever followed one cannot change it.
    private static string FirstLine(string text)
        => text.Split('\n', 2)[0].Trim();

    // Whether a branch name is one git resolves a ref under: no empty
    // part, no `..`, no control character, no blank, none of the
    // characters git refuses in a ref name. The name came from git
    // itself either way — the check is the belt that keeps this
    // reader's answer a ref name, never a value that reaches a later
    // git read as anything else.
    private static bool IsLegalBranch(string branch)
    {
        return branch.Length > 0
            && !branch.Contains("..", StringComparison.Ordinal)
            && !branch.EndsWith('/', StringComparison.Ordinal)
            && !branch.EndsWith(".lock", StringComparison.Ordinal)
            && !branch.Any(static c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '~' or '^' or ':' or '?' or '*' or '[' or '\\');
    }
}
