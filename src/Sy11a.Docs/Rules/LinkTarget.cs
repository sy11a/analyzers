using System.Text.RegularExpressions;

namespace Sy11a.Docs.Rules;

// The target of a link: the path it names, the fragment it names and the
// kind of the target.
//
// The parse follows the grammar of the links of a Markdown document (case
// 0009 R-031, R-032): a link that names nothing is not checked, a link
// that names another repository is not checked either, a link with a
// scheme is a link of the network, and the rest is a path of the
// repository with the fragment that names a heading of the target.
//
// An autolink is written in angle brackets, and the URL of the autolink is
// the text between the brackets.
//
// The path of a target that starts with a '/' is a path of the root of the
// repository (FromRoot), and the path of any other target is a path of the
// directory of the file that holds the link. The resolution of the path is
// the work of the rule.
//
// A path of the machine is no path of the repository: a `file:` URL, a
// drive of the machine (`C:`) and a UNC path (`\\host\x`, also written
// with mixed slashes) name one, and the rule reports it (R-031, ruling
// of the review 2026-10-26).
internal sealed partial record LinkTarget(LinkTargetKind Kind, string Path, bool FromRoot, string? Fragment, bool PlainView)
{
    // A scheme of a URL: a letter, then letters, digits, '+', '.' and '-',
    // and a ':'. The pattern carries a timeout (MA0009).
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*:", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SchemePattern { get; }

    // The target of a link: the URL of the link and the text that holds
    // it. The text is the plain text of the link, and it names another
    // repository when it has the form `<repo>:<path>`.
    internal static LinkTarget Parse(string url, string text)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(text);

        string trimmed = Trimmed(url);
        if (trimmed.Length is 0)
        {
            // A link with no URL names nothing.
            return NotChecked();
        }

        // The decoded URL is read for the scheme and the UNC start only:
        // an escape that names a ':' or a '\' hides a path of the machine.
        // The decode happens once, so a second decode would turn `%255C`
        // into a '\'.
        string decoded = Decode(trimmed);

        if (IsMachinePath(trimmed) || IsMachinePath(decoded))
        {
            // A `file:` URL, a drive of the machine (`C:`) and a UNC path
            // (`\\host\x`) name a path of the machine, and the rule
            // reports it. The path of the machine is read before the
            // form of another repository, so that a `file:` URL is no
            // link of another repository.
            return MachinePath();
        }

        if (CrossRepositoryForm.IsMatch(text) || CrossRepositoryForm.IsMatch(trimmed))
        {
            // The link names a file of another repository, and the gate
            // cannot check it here.
            return CrossRepository();
        }

        if (IsNetwork(decoded))
        {
            // A link with a scheme, and a link of the network without one,
            // name the network, and the gate checks neither.
            return NotChecked();
        }

        return OfUrl(trimmed);
    }

    // The URL of a link: the text as it is written, without the spaces
    // around it.
    //
    // An autolink is written in angle brackets, and the URL of the
    // autolink is the text between the brackets.
    private static string Trimmed(string url)
    {
        string trimmed = url.Trim();

        if (trimmed.Length > 1 && trimmed[0] is '<' && trimmed[^1] is '>')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return trimmed;
    }

    // The target of a link that names a path of the repository: a link
    // with no path names the file that holds it, and a link whose path
    // uses a '\' as a separator names no path of the repository.
    private static LinkTarget OfUrl(string url)
    {
        (string path, string? fragment, bool plainView) = Split(url);

        if (path.Length is 0)
        {
            // The link names the file that holds it, and only its fragment
            // is checked.
            return new LinkTarget(LinkTargetKind.SameFile, string.Empty, FromRoot: false, Fragment: fragment, PlainView: plainView);
        }

        if (path.Contains('\\', StringComparison.Ordinal))
        {
            // The path uses a '\' as a separator, and it is not the
            // separator of the paths of the repository.
            return new LinkTarget(LinkTargetKind.Backslash, path, FromRoot: false, Fragment: fragment, PlainView: plainView);
        }

        return OfPath(path, fragment, plainView);
    }

    // The target of a link the gate checks neither: a link of the
    // network and a link with no URL.
    private static LinkTarget NotChecked()
        => new(LinkTargetKind.NotChecked, string.Empty, FromRoot: false, Fragment: null, PlainView: false);

    // The target of a link that names a path of the machine.
    private static LinkTarget MachinePath()
        => new(LinkTargetKind.MachinePath, string.Empty, FromRoot: false, Fragment: null, PlainView: false);

    // The target of a link that names a file of another repository.
    private static LinkTarget CrossRepository()
        => new(LinkTargetKind.CrossRepository, string.Empty, FromRoot: false, Fragment: null, PlainView: false);

    // The target of a link that names a path of the repository: a path that
    // starts with a '/' is a path of the root of the repository, and a
    // trailing '/' names the directory itself.
    private static LinkTarget OfPath(string path, string? fragment, bool plainView)
    {
        bool fromRoot = path.StartsWith('/', StringComparison.Ordinal);
        if (fromRoot)
        {
            // A path that starts with a '/' is a path of the root of the
            // repository.
            path = path[1..];
        }

        if (path.EndsWith('/', StringComparison.Ordinal))
        {
            // A trailing '/' names the directory itself.
            path = path[..^1];
        }

        return new LinkTarget(LinkTargetKind.Path, path, FromRoot: fromRoot, Fragment: fragment, PlainView: plainView);
    }

    // True when the URL names a path of the machine: a UNC path, a drive
    // of the machine (`C:`) or a `file:` URL.
    //
    // A UNC path names a path of the machine: it starts with two
    // separators of which at least one is a '\'. A scheme of one letter is
    // a drive of the machine, and a `file:` URL names a file of the
    // machine.
    private static bool IsMachinePath(string url)
    {
        if (IsUnc(url))
        {
            return true;
        }

        string? scheme = SchemeOf(url);
        return scheme is not null
            && (scheme.Length is 1 || string.Equals(scheme, "file", StringComparison.OrdinalIgnoreCase));
    }

    // True when the URL names the network: it has a scheme, or it starts
    // with two '/' and no scheme.
    private static bool IsNetwork(string url)
    {
        if (SchemeOf(url) is not null)
        {
            return true;
        }

        return url.StartsWith("//", StringComparison.Ordinal);
    }

    // The scheme of the URL, or null when the URL has no scheme.
    private static string? SchemeOf(string url)
    {
        Match match = SchemePattern.Match(url);
        return match.Success ? match.Value.TrimEnd(':') : null;
    }

    // True when the URL starts with a UNC path: two separators of which
    // at least one is a '\'.
    //
    // `\\host\x`, `\/host/x` and `/\host/x` are one UNC path, and they
    // name a path of the machine. Two '/' are no UNC path: they name a
    // link of the network.
    private static bool IsUnc(string url)
    {
        if (url.Length < 2)
        {
            return false;
        }

        if (!IsSeparator(url[0]) || !IsSeparator(url[1]))
        {
            return false;
        }

        return url[0] == '\\' || url[1] == '\\';
    }

    // True when the character is a separator of a path: a '/' or a '\'.
    private static bool IsSeparator(char c)
        => c is '/' or '\\';

    // The path, the fragment and the plain view of a URL: the fragment is
    // the part behind the first '#', the query is the part behind the
    // first '?', and the path is what is left of it.
    //
    // The URL comes raw: the path and the fragment are split apart on
    // the '#' and the '?' that are written, and each of them is decoded
    // once, so an encoded '#' or '?' stays a part of the path, and an
    // escape that names no byte stays as it is written.
    private static (string Path, string? Fragment, bool PlainView) Split(string url)
    {
        string rest = url;
        string? fragment = null;

        int hash = rest.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            fragment = rest[(hash + 1)..];
            rest = rest[..hash];
        }

        string path = rest;
        bool plainView = false;

        int question = rest.IndexOf('?', StringComparison.Ordinal);
        if (question >= 0)
        {
            plainView = IsPlainView(rest[(question + 1)..]);
            path = rest[..question];
        }

        return (Decode(path), fragment is null ? null : Decode(fragment), plainView);
    }

    // True when the query asks for the plain view of the file: it holds
    // the parameter `plain=1`.
    private static bool IsPlainView(string query)
    {
        foreach (string parameter in query.Split('&'))
        {
            if (string.Equals(parameter, "plain=1", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // The text with its percent-escapes decoded.
    //
    // The decode happens once: the URL is decoded before the scheme and
    // the UNC start are read, and the path and the fragment are decoded
    // apart, each of them once.
    private static string Decode(string text)
        => Uri.UnescapeDataString(text);
}
