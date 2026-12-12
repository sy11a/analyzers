using Sy11a.Gate;

namespace Sy11a.Git.Rules;

// The one construction of a finding about a path (case 0010 R-063, R-064):
// a file the rule found at the head or in the change.
//
// A path is a file: the finding sits on the line 1 of it, and the path is
// the subject of the finding. The fix is a safe one that adds a commit and
// touches no shared ref. Every rule that reports on a path builds its
// finding here, so the shape of the finding is the same everywhere.
internal static class PathFinding
{
    // The finding of a path: the rule that found it, the path the
    // finding is about, the text of the finding, and the fix that undoes
    // it.
    public static Finding Create(string ruleId, string path, string message, string fixCommand)
        => Create(ruleId, path, subject: path, message, fixCommand, level: "error");

    // The finding of a path whose subject is another thing than the path
    // itself (a directory the file the finding sits on governs), at a
    // level of the rule's own, and with no fix when the rule can write
    // none.
    public static Finding Create(string ruleId, string path, string subject, string message, string? fixCommand, string level)
    {
        return new Finding(
            RuleId: ruleId,
            Level: level,
            Message: message,
            Path: path,
            StartLine: 1,
            StartColumn: 1,
            EndLine: 1,
            EndColumn: 1,
            Projects: [],
            TargetFrameworks: [],
            Details: new FindingDetails(
                Subject: subject,
                FixSafety: "safe",
                FixCommand: fixCommand,
                FixSharedRef: false));
    }
}
