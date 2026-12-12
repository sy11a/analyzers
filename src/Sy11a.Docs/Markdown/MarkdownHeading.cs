namespace Sy11a.Docs.Markdown;

// A Markdown heading and its place in the source file.
internal sealed record MarkdownHeading(int Level, string Text, int Line);
