using System.Globalization;
using System.Text;

namespace Sy11a.Deps.Inputs;

// The identity of one remote (case 0011 R-063): the name the scan's
// document keys a repository's findings by, the name its refs carry
// and the name its not-checked lines are prefixed with. It is
// normalised, so it never carries a credential and never spells one
// remote two ways.
//
// The rules, one place:
// - a url of a scheme the gate reads as a remote — http, https, ssh,
//   git and their ssh spellings — is the host and the path alone: the
//   user info (`Uri.UserInfo`: the `user:token@` of a url that carries
//   a credential) is dropped, the host is lowercased and keeps its
//   port, and the path loses its leading `/` and a trailing `.git`;
// - a url of such a scheme that the parser cannot read — one whose
//   credential carries a raw `/`, `https://u:a/b@host/x` — is read by
//   hand: the credential is dropped whole, the host and the path are
//   what is left of it, and the authority never reaches the identity;
// - the scp-like spelling `user@host:path` — with the user or, as git
//   reads it too, without one (`host:path`) — is the same remote as
//   the url of that host and path, so it is normalised the same way;
// - every other text — a local path, a scheme the gate does not read
//   as a remote, a url the gate could not read — is the identity as it
//   stands, with the credentials of a url in it removed: the key of a
//   repository with no `origin` is its own git dir, and nothing about
//   it is a remote at all.
//
// So one remote written `https://host/owner/repo.git`,
// `https://host/owner/repo`, `git@host:owner/repo.git` and
// `host:owner/repo.git` is one group, one key and one set of findings
// — and a url that carries a credential reaches the document, the
// clerk's issues and the run's stderr without it.
internal static class RemoteIdentity
{
    // The suffix a repository's path may end with: the same repository
    // spelled with and without it is one remote. That one spelling also
    // collapses `x` and `x.git` of one generic server into one group —
    // accepted (#1047): the forges the fleet's repositories sit on —
    // GitHub, GitLab, Azure DevOps — treat the two spellings as one
    // repository, and a generic server that carries two distinct ones
    // under these names does not hide the collapse either, for the walk
    // names the second checkout in its not-checked lines: the document
    // shows what was scanned once and what was left unread.
    private const string GitSuffix = ".git";

    // The identity of a remote, normalised: no credential in it, one
    // spelling for one remote. The text as it stands when it names no
    // remote the gate reads as one.
    public static string Normalize(string remote)
    {
        ArgumentNullException.ThrowIfNull(remote);

        string text = remote.Trim();
        if (text.Length is 0)
        {
            return text;
        }

        if (Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && IsRemoteScheme(uri.Scheme))
        {
            if (uri.Host.Length is 0)
            {
                return StripCredentials(text);
            }

            return IdentityOf(uri);
        }

        // A url of a remote scheme the parser could not read: it is
        // read by hand, so that it is one remote and not a text, and
        // so that its credential never reaches the identity.
        if (ReadByHand(text) is { } hand)
        {
            return hand;
        }

        return ScpLike(text) ?? StripCredentials(text);
    }

    // The identity of a url of a remote scheme: the host lowercased
    // and its port kept, and the path without its leading `/` and its
    // trailing `.git`.
    private static string IdentityOf(Uri uri)
    {
        string port = uri.IsDefaultPort
            ? string.Empty
            : ":" + uri.Port.ToString(CultureInfo.InvariantCulture);
        return uri.Host.ToLowerInvariant() + port + "/" + Path(uri.AbsolutePath);
    }

    // The identity of a url of a remote scheme the parser could not
    // read: the credential of it is dropped by hand — one that
    // carries a raw `/` is a credential the parser cannot round — and
    // the host and the path of what is left are read by hand as well,
    // and the url is put together again without its credential and
    // read as a url, so that it is the same remote the parsed url of
    // the same spelling is. Null when the text is not such a url, or
    // when what is left of it names no host.
    private static string? ReadByHand(string text)
    {
        int scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme < 0 || !IsRemoteScheme(text[..scheme].ToLowerInvariant()))
        {
            return null;
        }

        int authority = scheme + 3;
        int at = CredentialEnd(text, authority);
        int start = at < 0 ? authority : at + 1;
        int end = AuthorityEnd(text, start);
        string host = text[start..end];
        if (host.Length is 0)
        {
            return null;
        }

        // The path of the url: from the '/' that ends the authority to
        // the '?' or the '#' that ends it.
        string path = string.Empty;
        if (end < text.Length && text[end] is '/')
        {
            int query = text.IndexOfAny(['?', '#'], end);
            path = query < 0 ? text[end..] : text[end..query];
        }

        string url = text[..scheme] + "://" + host + path;
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && IsRemoteScheme(uri.Scheme)
            ? IdentityOf(uri)
            : null;
    }

    // A text that may quote a remote — git's own words about a remote
    // that did not answer — with the credentials of every url in it
    // removed: the user info of an authority is dropped, the rest of
    // the text is kept as it stands. The lines that carry such a text
    // go into the document, and a credential must not reach it.
    public static string StripCredentials(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        StringBuilder builder = new(text.Length);
        int index = 0;
        while (index < text.Length)
        {
            int scheme = text.IndexOf("://", index, StringComparison.Ordinal);
            if (scheme < 0)
            {
                _ = builder.Append(text, index, text.Length - index);
                break;
            }

            int authority = scheme + 3;
            int at = CredentialEnd(text, authority);
            int start = at < 0 ? authority : at + 1;
            int end = AuthorityEnd(text, start);
            _ = builder.Append(text, index, authority - index);
            _ = builder.Append(text, start, end - start);
            index = end;
        }

        return builder.ToString();
    }

    // The '@' that ends the credential of the url at `authority`: the
    // last one of the authority — the text up to the first '/', '?' or
    // '#' of it — because a credential may carry an '@' of its own. A
    // credential may carry a raw '/' as well, which the authority stops
    // at: `https://u:a/b@host/x` is one url whose credential is
    // `u:a/b` and whose host is `host`. Such a credential is only taken
    // when it has the `user:password` shape and no blank in it, so
    // that a url whose path carries an '@' of its own is not read as
    // one. Minus one when the url carries no credential.
    private static int CredentialEnd(string text, int authority)
    {
        int end = AuthorityEnd(text, authority);
        int at = text.LastIndexOf('@', end - 1, end - authority, StringComparison.Ordinal);
        if (at >= authority)
        {
            return at;
        }

        int region = RegionEnd(text, authority);
        int later = text.LastIndexOf('@', region - 1, region - authority, StringComparison.Ordinal);
        if (later < authority)
        {
            return -1;
        }

        string named = text[authority..later];
        return named.Contains(':', StringComparison.Ordinal) && !named.Any(static c => char.IsWhiteSpace(c))
            ? later
            : -1;
    }

    // Whether a scheme is one the gate reads as a remote: the
    // transports git speaks over the network, and the two spellings of
    // git over ssh.
    private static bool IsRemoteScheme(string scheme)
        => scheme is "http" or "https" or "ssh" or "git" or "git+ssh" or "ssh+git";

    // The path of a remote, without its leading `/` and without a
    // trailing `.git`.
    private static string Path(string path)
    {
        string trimmed = path.Trim('/');
        return trimmed.EndsWith(GitSuffix, StringComparison.Ordinal)
            ? trimmed[..^GitSuffix.Length]
            : trimmed;
    }

    // The scp-like spelling of a remote, `user@host:path` or, without
    // a user, `host:path`: the same remote as the url of that host and
    // that path, so the identity is the host and the path. Null when
    // the text is not of that shape — a local path, a Windows drive
    // (`C:`), a url of a scheme the gate does not read as a remote.
    private static string? ScpLike(string text)
    {
        int at = text.IndexOf('@', StringComparison.Ordinal);
        if (at >= 1)
        {
            return ScpLikeWithUser(text, at);
        }

        return at < 0 ? ScpLikeWithoutUser(text) : null;
    }

    // The scp-like spelling with a user, `user@host:path`: the user is
    // dropped, the host and the path are what is left. The user carries
    // no `/` and no `:` (a `/` in it is the path of a url the parser
    // read differently, a `:` a scheme), and the host carries no `/`.
    // Null when the text is not of that shape.
    private static string? ScpLikeWithUser(string text, int at)
    {
        int colon = text.IndexOf(':', at, StringComparison.Ordinal);
        if (colon < 0)
        {
            return null;
        }

        string user = text[..at];
        string host = text[(at + 1)..colon];
        if (user.Contains('/', StringComparison.Ordinal)
            || user.Contains(':', StringComparison.Ordinal)
            || host.Length is 0
            || host.Contains('/', StringComparison.Ordinal))
        {
            return null;
        }

        return host.ToLowerInvariant() + "/" + Path(text[(colon + 1)..]);
    }

    // The scp-like spelling without a user, `host:path`: git reads it
    // as the remote of that host and that path, and the gate reads it
    // the same way (#1047), so `host:owner/repo` is one group with
    // `git@host:owner/repo` and `https://host/owner/repo` — without
    // this read the same repository spelled both ways was two groups,
    // and the scan asked one remote for its answer twice. The text
    // before the colon is the host when it carries no `/` (a path with
    // a colon in it is no remote) and is longer than one character —
    // `C:` is a Windows drive, not a host. Three texts stay out of the
    // read: one that carries a `://` — a url of a scheme the gate does
    // not read as a remote is no scp-like spelling; one whose colon a
    // slash follows and only digits stand between — `host:8443/app` is
    // the identity the gate itself wrote for the url of that host and
    // port (`IdentityOf`), and an identity must be a fixed point of
    // this read, so a port is never taken for a path's first owner;
    // and one with an `@` in it, which the read with the user answers
    // or refuses above. Null for all of those.
    private static string? ScpLikeWithoutUser(string text)
    {
        if (text.Contains("://", StringComparison.Ordinal))
        {
            return null;
        }

        int colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return null;
        }

        string host = text[..colon];
        if (host.Length <= 1 || host.Contains('/', StringComparison.Ordinal))
        {
            return null;
        }

        string after = text[(colon + 1)..];
        int slash = after.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0 && IsDigits(after[..slash]))
        {
            return null;
        }

        return host.ToLowerInvariant() + "/" + Path(after);
    }

    // Whether every character of a text is an ASCII digit: the shape of
    // a port in the identity the gate writes, `host:port/path`.
    private static bool IsDigits(string text)
    {
        foreach (char character in text)
        {
            if (character is not (>= '0' and <= '9'))
            {
                return false;
            }
        }

        return true;
    }

    // The end of an authority: the first character that ends it — the
    // start of the path, of the query or of the fragment, a blank, or
    // a quote.
    private static int AuthorityEnd(string text, int start)
    {
        for (int index = start; index < text.Length; index++)
        {
            char character = text[index];
            if (character is '/' or '?' or '#' or '"' or '\'')
            {
                return index;
            }

            if (char.IsWhiteSpace(character))
            {
                return index;
            }
        }

        return text.Length;
    }

    // The end of the region of a url that carries its path: the first
    // '?' or '#' of it. The path may carry an '@' of its own, and the
    // credential of the url may too — the credential is what the
    // '@' before it ends.
    private static int RegionEnd(string text, int start)
    {
        for (int index = start; index < text.Length; index++)
        {
            if (text[index] is '?' or '#')
            {
                return index;
            }
        }

        return text.Length;
    }
}
