namespace Sy11a.Git.Rules;

// One part of a git pathname glob: its kind, the character a literal
// stands for, and the set a class names.
internal sealed record WildmatchToken(WildmatchTokenKind Kind, char Literal, WildmatchClass? Class)
{
    // The parts that stand for no character of their own.
    public static WildmatchToken AnyChar { get; } = new(WildmatchTokenKind.AnyChar, '\0', Class: null);

    public static WildmatchToken Star { get; } = new(WildmatchTokenKind.Star, '\0', Class: null);

    public static WildmatchToken DoubleStar { get; } = new(WildmatchTokenKind.DoubleStar, '\0', Class: null);

    public static WildmatchToken DirectoryStar { get; } = new(WildmatchTokenKind.DirectoryStar, '\0', Class: null);

    // The part that stands for the character itself.
    public static WildmatchToken Of(char literal) => new(WildmatchTokenKind.Literal, literal, Class: null);

    // Whether the part, one that takes exactly one character, takes this
    // one. A star takes runs, not one character: the matcher handles it.
    public bool Accepts(char c)
    {
        return Kind switch
        {
            WildmatchTokenKind.Literal => c == Literal,
            WildmatchTokenKind.AnyChar => c is not '/',
            WildmatchTokenKind.Class => Class?.Accepts(c) is true,
            _ => false,
        };
    }
}
