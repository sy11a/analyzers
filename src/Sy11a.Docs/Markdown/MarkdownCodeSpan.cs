namespace Sy11a.Docs.Markdown;

// A Markdown code span and its place in the source file.
internal sealed record MarkdownCodeSpan(string Content, int Line, int Column);
