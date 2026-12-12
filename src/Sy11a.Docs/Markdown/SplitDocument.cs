namespace Sy11a.Docs.Markdown;

// A Markdown file split into its frontmatter (null when it has none) and its
// body. BodyStartLine is the 1-based line of the file on which the body
// starts, so a line of the body maps back to a line of the file.
internal sealed record SplitDocument(Frontmatter? Frontmatter, string Body, int BodyStartLine);
