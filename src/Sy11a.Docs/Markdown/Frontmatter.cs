namespace Sy11a.Docs.Markdown;

// The YAML frontmatter of a Markdown file and the lines of its two `---`
// markers (case 0009 R-130): the YAML between the markers, without their
// line endings, and the 1-based lines of the file the markers stand on.
internal sealed record Frontmatter(string Yaml, int StartLine, int EndLine);
