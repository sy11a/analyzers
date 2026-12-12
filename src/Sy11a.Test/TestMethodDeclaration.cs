namespace Sy11a.Test;

// One xUnit test method as the TRX names it: the key "Namespace.Class.Method"
// (nested classes joined with '+'), the 1-based start and end line of the
// whole declaration, attributes included, and whether any [Fact]/[Theory]
// attribute turns the test off with Skip, SkipUnless or SkipWhen.
// The vacuity fields (#1120): BodyHash is the hash of the method syntax with
// trivia, the identifier and any [Trait("Pins", ...)] attribute left out, so
// a format-only edit, a rename or adding the marker keeps it; PinsReason is
// the reason of the Pins marker, or null when there is none (an empty reason
// or one under 12 characters is no marker); IsTheory is true for a [Theory];
// InlineDataCount is the number of [InlineData] attributes; OnlyInlineData is
// true when the method has [InlineData] and no other data attribute (a name
// ending in "Data": MemberData, ClassData, ...), so a count difference
// between two versions is meaningful.
internal sealed record TestMethodDeclaration(
    string Key,
    int StartLine,
    int EndLine,
    bool Skipped,
    string BodyHash,
    string? PinsReason,
    bool IsTheory,
    int InlineDataCount,
    bool OnlyInlineData);
