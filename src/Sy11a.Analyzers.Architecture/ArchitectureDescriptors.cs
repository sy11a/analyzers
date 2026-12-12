using Microsoft.CodeAnalysis;

namespace Sy11a.Analyzers.Architecture;

// The shared factory the architecture-rule `DiagnosticDescriptor`
// goes through (case 0005 step 4). One definition keeps the
// analyzers' descriptor blocks identical apart from the four
// arguments that actually vary between rules: the id, the title,
// the message format and the description. Severity, category and
// enabled-by-default are the same for every architecture rule.
// The `CompilationEnd` tag is the convention for rules that report
// at compilation end (SYA0003, SYA0004, the SYA01xx metrics, the
// SYA02xx shapes, SYA0901); the per-syntax-node rules SYA0001 and
// SYA0002 pass `compilationEnd: false` to omit it.
//
// Every rule carries a description (why the rule exists, so an IDE
// hover shows the reason) and the help link of the document that
// specifies it (case 0003, R-055: the table of the SYA ids).
internal static class ArchitectureDescriptors
{
    // The document that specifies the architecture rules (case 0003,
    // R-055). Every SYA id is listed there, so every architecture
    // descriptor points at it.
    public const string HelpLink = "https://github.com/sy11a/sy11a_analyzers/blob/master/docs/cases/0003-architecture-gate/spec.md";

    public static DiagnosticDescriptor Error(
        string id,
        string title,
        string messageFormat,
        string description,
        bool compilationEnd = true)
    {
        return new(
            id,
            title,
            messageFormat,
            "Architecture",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            description: description,
            helpLinkUri: HelpLink,
            customTags: compilationEnd ? [WellKnownDiagnosticTags.CompilationEnd] : []);
    }
}
