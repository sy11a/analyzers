using System.Text;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Check;

// Plan 0001 M7, T72: BuildClassifier takes the logger's diagnostics instead of the
// stdout regex. An error whose code is a known rule id is skipped (the SARIF finding
// covers it). Any other error becomes SY-BUILD with the standard
// `<file>(<line>,<col>): error <code>: <message>` shape, deduplicated by code, or by
// text when the diagnostic has no code.
//
// The output-tail fallback stays: a non-zero build exit with no error diagnostic
// yields SY-BUILD with the tail. With no record (a reader problem), the reader's
// SY-BUILDLOG replaces the classification - the caller sees the SY-BUILDLOG first
// and short-circuits, so the tail fallback does not run.
internal static class BuildClassifier
{
    private const string BuildProblemId = "SY-BUILD";

    public static IReadOnlyList<ToolProblem> Classify(
        BuildEvidence? evidence,
        int buildExitCode,
        IReadOnlyCollection<CompiledProject> compiledProjects,
        IReadOnlySet<string> knownRuleIds,
        string buildOutput)
    {
        ArgumentNullException.ThrowIfNull(compiledProjects);
        ArgumentNullException.ThrowIfNull(knownRuleIds);

        _ = compiledProjects;

        if (evidence is null)
        {
            return [];
        }

        List<ToolProblem> problems = [];
        HashSet<string> seenByCode = [with(StringComparer.Ordinal)];
        HashSet<string> seenByText = [with(StringComparer.Ordinal)];
        bool anyErrorEncountered = ClassifyDiagnostics(evidence, knownRuleIds, seenByCode, seenByText, problems);

        if (buildExitCode is not 0 && !anyErrorEncountered)
        {
            problems.Add(new ToolProblem(BuildProblemId, OutputTail(buildOutput, 20)));
        }

        return problems;
    }

    private static bool ClassifyDiagnostics(BuildEvidence evidence, IReadOnlySet<string> knownRuleIds,
        HashSet<string> seenByCode, HashSet<string> seenByText, List<ToolProblem> problems)
    {
        bool anyErrorEncountered = false;
        foreach (BuildEvidenceDiagnostic diagnostic in evidence.Diagnostics)
        {
            if (!string.Equals(diagnostic.Severity, "error", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            anyErrorEncountered = true;

            string code = diagnostic.Code;
            bool hasCode = !string.IsNullOrEmpty(code);
            if (hasCode && knownRuleIds.Contains(code))
            {
                continue;
            }

            string text = BuildErrorText(diagnostic);
            if (hasCode)
            {
                if (!seenByCode.Add(code))
                {
                    continue;
                }
            }
            else if (!seenByText.Add(text))
            {
                continue;
            }

            problems.Add(new ToolProblem(BuildProblemId, text));
        }

        return anyErrorEncountered;
    }

    // The standard compiler-error line shape: `<file>(<line>,<col>): error <code>:
    // <message>`. A diagnostic without a file omits the parenthesised position.
    private static string BuildErrorText(BuildEvidenceDiagnostic diagnostic)
    {
        string code = string.IsNullOrEmpty(diagnostic.Code) ? string.Empty : diagnostic.Code;
        string message = string.IsNullOrEmpty(diagnostic.Message) ? string.Empty : diagnostic.Message;

        StringBuilder builder = new();
        if (!string.IsNullOrEmpty(diagnostic.File))
        {
            _ = builder.Append(diagnostic.File);
            if (diagnostic.Line > 0 && diagnostic.Column > 0)
            {
                EvidenceCrossCheck.AppendLineColumn(builder, diagnostic.Line, diagnostic.Column);
            }

            _ = builder.Append(": ");
        }

        if (code.Length > 0)
        {
            _ = builder.Append("error ").Append(code).Append(": ");
        }
        else
        {
            _ = builder.Append("error: ");
        }

        _ = builder.Append(message);
        return builder.ToString();
    }

    private static string OutputTail(string buildOutput, int lines)
    {
        if (string.IsNullOrEmpty(buildOutput))
        {
            return string.Empty;
        }

        List<string> tail = [.. buildOutput
            .Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .TakeLast(lines),
        ];
        return string.Join(Environment.NewLine, tail);
    }
}
