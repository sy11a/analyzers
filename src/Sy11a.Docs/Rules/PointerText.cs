namespace Sy11a.Docs.Rules;

// The three shapes of the text of a `CLAUDE.md` that is a regular file.
internal enum PointerText
{
    // The pointer form: the only non-blank line is the pointer line the
    // pair names (`@AGENTS.md`, or `@../AGENTS.md` for the project file
    // of a directory).
    Pointer,

    // The empty file: the file holds no non-blank line at all.
    Empty,

    // Any other content: a second instruction file of its own.
    Other,
}
