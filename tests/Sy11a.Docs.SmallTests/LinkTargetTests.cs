using Sy11a.Docs.Rules;

namespace Sy11a.Docs.SmallTests;

/// <summary>
/// The grammar of a link target (case 0009 R-031, R-032 and the clarification session 2026-10-26, slice 9): which links are not checked,
/// which name another repository or a path of the machine, and how the rest splits into a path, a fragment and a plain view.
/// </summary>
public sealed class LinkTargetTests
{
    // Every case is "url, text, kind, path, from root, fragment, plain view". The path is the decoded path, without the leading '/' and the
    // trailing '/'.
    public static TheoryData<string, string, string, string, bool, string?, bool> Cases { get; } = new()
    {
        // A link of the network, or with a scheme, is not checked.
        { "http://example.org/a", string.Empty, "NotChecked", string.Empty, false, null, false },
        { "https://example.org/a#frag", string.Empty, "NotChecked", string.Empty, false, null, false },
        { "ftp://host/file.txt", string.Empty, "NotChecked", string.Empty, false, null, false },
        { "vscode://file/x", string.Empty, "NotChecked", string.Empty, false, null, false },
        { "//host/x", string.Empty, "NotChecked", string.Empty, false, null, false },
        { "HTTPS://example.org", string.Empty, "NotChecked", string.Empty, false, null, false },
        // A link with no URL names nothing.
        { string.Empty, string.Empty, "NotChecked", string.Empty, false, null, false },
        { "   ", string.Empty, "NotChecked", string.Empty, false, null, false },
        // A path of the machine: a file URL, a drive, a UNC path in every mix of the separators, and the same behind one percent-escape.
        { "file:///x", string.Empty, "MachinePath", string.Empty, false, null, false },
        { "file:/x", string.Empty, "MachinePath", string.Empty, false, null, false },
        { "FILE:x", string.Empty, "MachinePath", string.Empty, false, null, false },
        { "C:/x", string.Empty, "MachinePath", string.Empty, false, null, false },
        { "c:\\x", string.Empty, "MachinePath", string.Empty, false, null, false },
        { "\\\\host\\x", string.Empty, "MachinePath", string.Empty, false, null, false },
        { "\\/host/x", string.Empty, "MachinePath", string.Empty, false, null, false },
        { "/\\host/x", string.Empty, "MachinePath", string.Empty, false, null, false },
        { "file%3A/x", string.Empty, "MachinePath", string.Empty, false, null, false },
        { "%5C%5Chost/x", string.Empty, "MachinePath", string.Empty, false, null, false },
        // The escapes are decoded once: a double-escaped UNC path is a path with '%5C' in it.
        { "%255C%255Chost", string.Empty, "Path", "%5C%5Chost", false, null, false },
        // Another repository, written in the text of the link or in its URL.
        { "x.md", "other-repo:docs/a.md", "CrossRepository", string.Empty, false, null, false },
        { "x.md", "  other-repo:docs/a.md  ", "CrossRepository", string.Empty, false, null, false },
        { "other-repo:docs/a.md", string.Empty, "CrossRepository", string.Empty, false, null, false },
        { "other.repo:a.md", string.Empty, "CrossRepository", string.Empty, false, null, false },
        // A line number is no repository.
        { "x.md:12", string.Empty, "NotChecked", string.Empty, false, null, false },
        { "docs/a.md:3", string.Empty, "Path", "docs/a.md:3", false, null, false },
        { "a.md", "x.md:12", "Path", "a.md", false, null, false },
        { "a.md", "docs/a.md:3", "Path", "a.md", false, null, false },
        // The same file.
        { "#frag", string.Empty, "SameFile", string.Empty, false, "frag", false },
        { "#", string.Empty, "SameFile", string.Empty, false, string.Empty, false },
        { "?q", string.Empty, "SameFile", string.Empty, false, null, false },
        { "?plain=1", string.Empty, "SameFile", string.Empty, false, null, true },
        { "?plain=1#frag", string.Empty, "SameFile", string.Empty, false, "frag", true },
        // A path, with its fragment and its query.
        { "a.md", string.Empty, "Path", "a.md", false, null, false },
        { " docs/a.md ", string.Empty, "Path", "docs/a.md", false, null, false },
        { "docs/a.md#part", string.Empty, "Path", "docs/a.md", false, "part", false },
        { "a.md?plain=1", string.Empty, "Path", "a.md", false, null, true },
        { "a.md?x=1&plain=1#h", string.Empty, "Path", "a.md", false, "h", true },
        { "a.md?plain=10", string.Empty, "Path", "a.md", false, null, false },
        { "a.md?q=1", string.Empty, "Path", "a.md", false, null, false },
        { "a.md#x?plain=1", string.Empty, "Path", "a.md", false, "x?plain=1", false },
        { "../up/a.md", string.Empty, "Path", "../up/a.md", false, null, false },
        { "~/home.md", string.Empty, "Path", "~/home.md", false, null, false },
        // Percent-escapes: decoded once, the path and the fragment apart. '%23' is a '#' of the path, not the start of a fragment.
        { "a%20b.md", string.Empty, "Path", "a b.md", false, null, false },
        { "%C3%A9.md", string.Empty, "Path", "\u00e9.md", false, null, false },
        { "a.md#h%20x", string.Empty, "Path", "a.md", false, "h x", false },
        { "a%23b.md", string.Empty, "Path", "a#b.md", false, null, false },
        { "a%23b.md#c%23d", string.Empty, "Path", "a#b.md", false, "c#d", false },
        { "a%zz.md", string.Empty, "Path", "a%zz.md", false, null, false },
        { "a.md#%zz", string.Empty, "Path", "a.md", false, "%zz", false },
        { "a+b.md", string.Empty, "Path", "a+b.md", false, null, false },
        // The root of the repository, and a trailing '/'.
        { "/root/a.md", string.Empty, "Path", "root/a.md", true, null, false },
        { "/", string.Empty, "Path", string.Empty, true, null, false },
        { "docs/", string.Empty, "Path", "docs", false, null, false },
        { "/docs/#h", string.Empty, "Path", "docs", true, "h", false },
        // A '\' in the path, also behind a percent-escape.
        { "docs\\a.md", string.Empty, "Backslash", "docs\\a.md", false, null, false },
        { "..\\a.md#h", string.Empty, "Backslash", "..\\a.md", false, "h", false },
        { "a%5Cb.md", string.Empty, "Backslash", "a\\b.md", false, null, false },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Parse_SplitsTheLinkIntoItsKindPathFragmentAndView(string href, string text, string kind, string path, bool fromRoot, string? fragment, bool plainView)
    {
        LinkTarget target = LinkTarget.Parse(href, text);

        Assert.Equal((kind, path, fromRoot, fragment, plainView), (target.Kind.ToString(), target.Path, target.FromRoot, target.Fragment, target.PlainView));
    }

    // A mailto link holds a '.', and it takes the form of another repository: either way it is skipped.
    [Fact]
    public void Parse_AMailtoLinkIsSkipped()
        => Assert.Contains(LinkTarget.Parse("mailto:someone@example.org", "mail").Kind, new[] { LinkTargetKind.NotChecked, LinkTargetKind.CrossRepository });

    [Fact]
    public void Parse_RefusesNull()
    {
        _ = Assert.Throws<ArgumentNullException>(() => LinkTarget.Parse(null!, string.Empty));
        _ = Assert.Throws<ArgumentNullException>(() => LinkTarget.Parse("a.md", null!));
    }
}
