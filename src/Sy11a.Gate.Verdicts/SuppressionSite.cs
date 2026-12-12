namespace Sy11a.Gate.Verdicts;

// One suppression site the profile run turns into a SY-SUPPRESS finding
// when it touches a changed line and (for a named site) names a rule the
// policy gates (case 0006 R-083). The directive/attribute's source span
// is 1-based: StartLine/StartColumn are the first character, EndLine the
// line that contains the last character of the span. RuleId is the
// rule the suppression names ("CA2000", "CA1822:message"), trimmed of
// any message tail and any leading/trailing whitespace; null when the
// attribute's checkId is not a compile-time constant string (fail
// closed, per R-083). Kind names the site shape:
//   - "pragma"     a `#pragma warning disable <ids>` directive;
//   - "attribute"  a `[SuppressMessage]` or `[UnconditionalSuppressMessage]`
//                  attribute whose name resolves to one of those types in
//                  the semantic model, or whose simple name is one of
//                  those names when the binding failed (fail closed).
// Path is repository-relative, '/' separated on every OS.
public sealed record SuppressionSite(
    string Path,
    int StartLine,
    int StartColumn,
    int EndLine,
    string? RuleId,
    string Kind);