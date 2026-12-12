namespace Sy11a.Docs.Markdown;

// The Markdown facts of a document. The anchors are the values of the `id`
// and `name` attributes of the `<a>` tags of the document, in the order of
// the document.
internal sealed record MarkdownFacts(
    IReadOnlyList<MarkdownImport> Imports,
    IReadOnlyList<MarkdownLink> Links,
    IReadOnlyList<MarkdownHeading> Headings,
    IReadOnlyList<MarkdownCodeSpan> CodeSpans,
    IReadOnlyList<string> HtmlAnchors);
