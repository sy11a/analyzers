using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sy11a.Gate.Workspace;

// Writes the profile report (R-004/R-005): camelCase indented JSON and a
// compact Markdown side by side under <ws>/reports, named
// <yyyyMMdd-HHmmss-fff>-<suffix>.json / .md (lint's suffix is `check`,
// arch's is `arch`), then prunes the folder to the newest ReportsKept
// pairs of the calling tool's suffix. Only the calling tool's
// *-<suffix>.json / *-<suffix>.md files are ever deleted; the operator's
// own reports and any other tool's stay. The Markdown is the same text
// printed to stdout, so what the caller reads is what the file holds.
public static class WorkspaceReportWriter
{
    private const int MaxNearbyLines = 50;
    private const int MaxBypassesLines = 50;
    private const int MaxAcceptedLines = 50;
    private const int MaxExpiredVerdictsLines = 50;
    private const string StampFormat = "yyyyMMdd-HHmmss-fff";

    // Shared with WorkspaceCensusWriter (R-030) so the census file
    // serialises with the same camelCase shape as the reports.
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    // Refuses (BuildSandboxException, SY-SANDBOX) a workspace that is no
    // longer the one the run's sandboxes pinned (WorkspacePinRecord, #1447).
    public static string Write(string workspacePath, ProfileReport report, string markdown, WorkspaceTool tool)
    {
        WorkspacePinRecord.RequireStillPinned(workspacePath);
        string reportsDirectory = Path.Combine(workspacePath, "reports");
        _ = Directory.CreateDirectory(reportsDirectory);
        string stamp = DateTime.UtcNow.ToString(StampFormat, CultureInfo.InvariantCulture);
        string jsonPath = Path.Combine(reportsDirectory, stamp + "-" + tool.FileSuffix + ".json");
        string markdownPath = Path.Combine(reportsDirectory, stamp + "-" + tool.FileSuffix + ".md");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, JsonOptions));
        File.WriteAllText(markdownPath, markdown);
        PruneReports(reportsDirectory, tool);
        return jsonPath;
    }

    public static string RenderMarkdown(ProfileReport report, WorkspaceTool tool)
    {
        StringBuilder sb = new();
        AppendStatusLine(sb, report, tool);
        AppendSandboxLine(sb, report);
        AppendFindingsSection(sb, "## Failing", report.Failing, maxLines: null);
        if (report.Warnings is { Count: > 0 } warnings)
        {
            AppendFindingsSection(sb, "## Warnings on changed lines", warnings, maxLines: null);
        }

        AppendFindingsSection(sb, "## Nearby", report.Nearby, MaxNearbyLines);
        AppendAcceptedSection(sb, report.Accepted);
        AppendExpiredVerdictsSection(sb, report.ExpiredVerdicts);
        AppendBypassesSection(sb, report.Bypasses, MaxBypassesLines);
        AppendProblemsSection(sb, report.Problems);
        AppendNotesSection(sb, report.Notes);
        return sb.ToString();
    }

    // The sandbox line of the check report (decision 0009), on its own line
    // right after the status line. Null prints nothing.
    private static void AppendSandboxLine(StringBuilder sb, ProfileReport report)
    {
        if (report.Sandbox is null)
        {
            return;
        }

        _ = sb.Append("sandbox: ").AppendLine(report.Sandbox);
    }

    // Notes never change the status or the exit code; they are listed after
    // the problems so the reader sees them without mistaking them for one.
    private static void AppendNotesSection(StringBuilder sb, IReadOnlyList<ProfileProblem>? notes)
    {
        if (notes is not { Count: > 0 })
        {
            return;
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine("## Notes");
        foreach (ProfileProblem note in notes)
        {
            _ = sb.Append("- ").Append(note.Id).Append(": ").AppendLine(note.Message);
        }
    }

    private static void AppendStatusLine(StringBuilder sb, ProfileReport report, WorkspaceTool tool)
    {
        string shortSha = report.BaseSha is { Length: >= 7 } baseSha ? baseSha[..7] : report.BaseSha ?? string.Empty;
        _ = sb.Append(tool.Name).Append(": ").Append(report.Status)
            .Append(" vs ").Append(report.BaseRef);
        if (shortSha.Length > 0)
        {
            _ = sb.Append(" (").Append(shortSha).Append(')');
        }

        _ = sb.Append(": ")
            .Append(report.Failing.Count).Append(" failing, ")
            .Append(report.Nearby.Count).Append(" nearby, ")
            .Append(report.UnchangedFileFindings).Append(" unchanged-file finding")
            .Append(report.UnchangedFileFindings is 1 ? string.Empty : "s");
        if (report.Bypasses.Count > 0)
        {
            _ = sb.Append(", ").Append(report.Bypasses.Count).Append(" bypass")
                .Append(report.Bypasses.Count is 1 ? string.Empty : "es")
                .Append(" in force");
        }

        if (report.Accepted is { Count: > 0 } accepted)
        {
            _ = sb.Append(", ").Append(accepted.Count).Append(" accepted");
        }

        if (report.ExpiredVerdicts is { Count: > 0 } expired)
        {
            _ = sb.Append(", ").Append(expired.Count).Append(" expired verdict")
                .Append(expired.Count is 1 ? string.Empty : "s");
        }

        if (report.Warnings is { Count: > 0 } warnings)
        {
            _ = sb.Append(", ").Append(warnings.Count).Append(" warning")
                .Append(warnings.Count is 1 ? string.Empty : "s");
        }

        if (report.Problems.Count > 0)
        {
            _ = sb.Append(", ").Append(report.Problems.Count).Append(" problem")
                .Append(report.Problems.Count is 1 ? string.Empty : "s");
        }

        _ = sb.AppendLine();
    }

    // The failing findings all show; the nearby ones cap at MaxNearbyLines
    // and name the rest - a legacy repository has thousands of them and the
    // report stays compact (R-005).
    private static void AppendFindingsSection(StringBuilder sb, string heading, IReadOnlyList<ProfileFinding> findings, int? maxLines)
    {
        if (findings.Count is 0)
        {
            return;
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine(heading);
        int shown = maxLines is null ? findings.Count : Math.Min(maxLines.Value, findings.Count);
        for (int i = 0; i < shown; i++)
        {
            ProfileFinding finding = findings[i];
            _ = sb.Append("- ").Append(finding.Path).Append(':').Append(finding.StartLine)
                .Append(' ').Append(finding.RuleId).Append(' ')
                .Append(finding.Message);
            if (finding.Kind is "unknown")
            {
                _ = sb.Append(" (no kind: blocks)");
            }

            _ = sb.AppendLine();
        }

        if (shown >= findings.Count)
        {
            return;
        }

        AppendMoreLine(sb, shown, findings.Count);
    }

    // Verdicts the lint accepted (case 0006 R-080): one line per finding,
    // same shape as the failing section so an operator scanning the report
    // sees both groups in the same order, then the verdict tail (`\u2014
    // verdict <approved>: <reason>`) the operator recorded in verdicts.yaml.
    // The cap mirrors the nearby cap; a legacy repository can accumulate
    // hundreds of accepted findings and the report stays compact.
    private static void AppendAcceptedSection(StringBuilder sb, IReadOnlyList<ProfileAcceptedFinding>? accepted)
    {
        if (accepted is null || accepted.Count is 0)
        {
            return;
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine("## Accepted by verdict");
        int shown = Math.Min(MaxAcceptedLines, accepted.Count);
        for (int i = 0; i < shown; i++)
        {
            ProfileAcceptedFinding entry = accepted[i];
            ProfileFinding finding = entry.Finding;
            _ = sb.Append("- ").Append(finding.Path).Append(':').Append(finding.StartLine)
                .Append(' ').Append(finding.RuleId).Append(' ')
                .Append(finding.Message)
                .Append(" \u2014 verdict ").Append(entry.Approved).Append(": ")
                .AppendLine(entry.Reason);
        }

        if (shown >= accepted.Count)
        {
            return;
        }

        AppendMoreLine(sb, shown, accepted.Count);
    }

    // Verdicts that no longer apply (case 0006 R-081): the head
    // compilations could not find the symbol (gone) or the body hash no
    // longer matches (changed). The verdict no longer covers its
    // finding, which therefore fails again until the operator renews or
    // drops it. The format mirrors the verdict entry: rule, symbol,
    // state, approval date and reason.
    private static void AppendExpiredVerdictsSection(StringBuilder sb, IReadOnlyList<ProfileExpiredVerdict>? expired)
    {
        if (expired is null || expired.Count is 0)
        {
            return;
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine("## Expired verdicts");
        int shown = Math.Min(MaxExpiredVerdictsLines, expired.Count);
        for (int i = 0; i < shown; i++)
        {
            ProfileExpiredVerdict verdict = expired[i];
            _ = sb.Append("- ").Append(verdict.Rule).Append(' ').Append(verdict.Symbol)
                .Append(": ").Append(verdict.State).Append(" (approved ")
                .Append(verdict.Approved).Append(": ")
                .AppendLine(verdict.Reason + ")");
        }

        if (shown >= expired.Count)
        {
            return;
        }

        AppendMoreLine(sb, shown, expired.Count);
    }

    // The pre-existing bypasses that the operator left in their config files
    // — a single rule-silencing line is a single line here, with the count of
    // changed files it covers. Shown but never failing; the cap mirrors the
    // nearby cap so a large editorconfig list stays compact.
    private static void AppendBypassesSection(StringBuilder sb, IReadOnlyList<ProfileBypass> bypasses, int maxLines)
    {
        if (bypasses.Count is 0)
        {
            return;
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine("## Bypasses in force");
        int shown = Math.Min(maxLines, bypasses.Count);
        for (int i = 0; i < shown; i++)
        {
            ProfileBypass bypass = bypasses[i];
            _ = sb.Append("- ").Append(bypass.RuleId).Append(' ').Append(bypass.Path).Append(':').Append(bypass.Line)
                .Append(" (covers ").Append(bypass.CoversChangedFiles.Count).Append(" changed file")
                .Append(bypass.CoversChangedFiles.Count is 1 ? string.Empty : "s").Append("): ")
                .AppendLine(bypass.Message);
        }

        if (shown >= bypasses.Count)
        {
            return;
        }

        AppendMoreLine(sb, shown, bypasses.Count);
    }

    private static void AppendProblemsSection(StringBuilder sb, IReadOnlyList<ProfileProblem> problems)
    {
        if (problems.Count is 0)
        {
            return;
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine("## Problems");
        foreach (ProfileProblem problem in problems)
        {
            _ = sb.Append("- ").Append(problem.Id).Append(": ").AppendLine(problem.Message);
        }
    }

    // The tail of every capped section: when the cap hid rows, one line
    // names how many the reader did not see.
    private static void AppendMoreLine(StringBuilder sb, int shown, int total)
    {
        if (shown >= total)
        {
            return;
        }

        _ = sb.Append("... and ").Append(total - shown).AppendLine(" more");
    }

    // Keeps the newest tool.ReportsKept pairs of the calling tool's suffix.
    // A file counts as a report only when its name is a StampFormat stamp
    // followed by -<suffix>.json or .md, so the operator's own files (such
    // as 0-arch.md or notes-check.md) are never deleted. The stamp's ordinal
    // order is its chronological order. Deletion is best-effort, like every
    // cleanup in the gate.
    private static void PruneReports(string reportsDirectory, WorkspaceTool tool)
    {
        try
        {
            HashSet<string> stamps = [with(StringComparer.Ordinal)];
            foreach (string file in Directory.EnumerateFiles(reportsDirectory))
            {
                if (TryReportStamp(Path.GetFileName(file), tool.FileSuffix, out string stamp))
                {
                    stamps.Add(stamp);
                }
            }

            List<string> ordered = [.. stamps.Order(StringComparer.Ordinal)];
            int excess = ordered.Count - tool.ReportsKept;
            for (int i = 0; i < excess; i++)
            {
                TryDeleteFile(Path.Combine(reportsDirectory, ordered[i] + "-" + tool.FileSuffix + ".json"));
                TryDeleteFile(Path.Combine(reportsDirectory, ordered[i] + "-" + tool.FileSuffix + ".md"));
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool TryReportStamp(string fileName, string fileSuffix, out string stamp)
    {
        stamp = string.Empty;
        string jsonSuffix = "-" + fileSuffix + ".json";
        string mdSuffix = "-" + fileSuffix + ".md";
        string? matchedSuffix = null;
        if (fileName.EndsWith(jsonSuffix, StringComparison.Ordinal))
        {
            matchedSuffix = jsonSuffix;
        }
        else if (fileName.EndsWith(mdSuffix, StringComparison.Ordinal))
        {
            matchedSuffix = mdSuffix;
        }

        if (matchedSuffix is null)
        {
            return false;
        }

        string candidate = fileName[..^matchedSuffix.Length];
        if (candidate.Length != StampFormat.Length
            || !DateTime.TryParseExact(candidate, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return false;
        }

        stamp = candidate;
        return true;
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
