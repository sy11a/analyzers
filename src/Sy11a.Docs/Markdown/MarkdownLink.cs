namespace Sy11a.Docs.Markdown;

// A Markdown link and its place in the source file. The text is the plain
// text of the link: the text of its label, or the URL of an autolink.
internal sealed record MarkdownLink(string Url, MarkdownLinkKind Kind, bool IsImage, int Line, int Column, string Text);
