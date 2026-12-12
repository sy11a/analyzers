namespace Sy11a.Docs.Markdown;

// An `@` import and its place in the source file.
internal sealed record MarkdownImport(string Path, int Line, int Column);
