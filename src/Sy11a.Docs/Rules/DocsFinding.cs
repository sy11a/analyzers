using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// The one construction of a finding of the docs gate (case 0009): every
// rule of the gate builds its finding here, so that the shape of the
// finding is the same everywhere.
//
// The rules have no fix of their own, so the finding carries no details.
// The region is the start of the place the rule names alone: the end of
// the region is zero, and only the start line goes into SARIF.
internal static class DocsFinding
{
    // The finding of a rule: the rule that found it, the file it is
    // about, the line and the column it names, and the text of the
    // finding. The level of the finding is `error`.
    public static Finding Create(string ruleId, string path, int line, int column, string message)
    {
        return new Finding(
            RuleId: ruleId,
            Level: "error",
            Message: message,
            Path: path,
            StartLine: line,
            StartColumn: column,
            EndLine: 0,
            EndColumn: 0,
            Projects: [],
            TargetFrameworks: []);
    }
}
