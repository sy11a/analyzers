using Microsoft.CodeAnalysis;

namespace Sy11a.Analyzers.TestGate;

// The descriptor the test-gate rules share: one category, one severity, one
// enabled flag, one help link. A rule that builds its descriptor through
// `Create` cannot drift into another category or another severity by a
// copy-paste, and the spec link stays the one the case's spec lives under.
internal static class TestGateRule
{
    // The spec every test-gate rule is documented in (case 0002).
    private const string HelpLink = "https://github.com/sy11a/sy11a_analyzers/blob/master/docs/cases/0002-test-gate/spec.md";

    // The descriptor of one test-gate rule: the id, the title, the message
    // format and the description the analyzer pins, plus the optional tags
    // (the `CompilationEnd` tag of a rule whose verdict is taken once the
    // whole compilation is in hand). Everything else - the category, the
    // severity, the enabled flag and the help link - is the same for every
    // rule of this package, so it is set here once.
    public static DiagnosticDescriptor Create(
        string id,
        string title,
        string messageFormat,
        string description,
        string[]? customTags = null)
    {
        return new DiagnosticDescriptor(
            id: id,
            title: title,
            messageFormat: messageFormat,
            category: "Sy11a.Tests",
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: description,
            helpLinkUri: HelpLink,
            // The descriptor takes the tags as a plain array, so "no tags"
            // travels as an empty one.
            customTags: customTags ?? []);
    }
}
