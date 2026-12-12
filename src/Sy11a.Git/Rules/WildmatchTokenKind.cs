namespace Sy11a.Git.Rules;

// The kinds of the parts of a git pathname glob (case 0010 R-068): one
// character of the text, or a star of one of the three forms git knows.
internal enum WildmatchTokenKind
{
    // One character, as it stands.
    Literal,

    // `?`: one character that is not a slash.
    AnyChar,

    // `[...]`: one character of a set, never a slash.
    Class,

    // `*`, and any `**` that does not stand between slashes: any run of
    // characters without a slash.
    Star,

    // `**` at the end after a slash, or the whole glob: everything.
    DoubleStar,

    // `**/` at the start or after a slash: zero or more whole directories.
    DirectoryStar,
}
