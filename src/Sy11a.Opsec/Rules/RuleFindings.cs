using Sy11a.Gate;

namespace Sy11a.Opsec.Rules;

// The pieces the gate's rules share (case 0013): the exemption question the two shape
// rules answer alike, the shape finding they emit alike, and the dedup every rule keeps -
// one place, so the rules do not grow copies of each other.
internal static class RuleFindings
{
    // The exemption question of a rule the settings can allowlist (R-032): an allowPaths
    // entry that names the rule's id and matches the file's path exempts the file from
    // it. SYO0001 never asks - it answers false itself (decision 0015).
    public static bool ExemptFor(ScannedFile file, PathExemptions exemptions, string ruleId)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(exemptions);
        return exemptions.IsExempt(file.Path, ruleId);
    }

    // One finding of a shape (R-024): the masked path, the location, and the message that
    // names the family's kind and the shape id only. The end of the region is its start:
    // the finding shows no length, no text.
    public static Finding ShapeFinding(string ruleId, ScannedFile file, int line, int column, OpsecShape shape)
    {
        return new Finding(
            ruleId,
            Level: "error",
            Message: shape.Kind + " shape (" + shape.Id + ")",
            Path: file.ShownPath,
            StartLine: line,
            StartColumn: column,
            EndLine: line,
            EndColumn: column,
            Projects: [],
            TargetFrameworks: []);
    }

    // The findings of one file, deduplicated before they reach the caller: one finding
    // per (file, line, column, message) - the path hit at 1:1 and a line-1 column-1
    // content hit of the same shape are one leak, shown once.
    public static void EmitDeduplicated(ICollection<Finding> findings, IReadOnlyList<Finding> found)
    {
        HashSet<(int Line, int Column, string Message)> seen = [];
        foreach (Finding finding in found)
        {
            if (seen.Add((finding.StartLine, finding.StartColumn, finding.Message)))
            {
                findings.Add(finding);
            }
        }
    }
}
