using System.Text;

namespace Sy11a.Gate;

// The Markdown report of a check. Repository text is a code span when it is a
// token a reader copies (a path, a name, a rule id, a fix command, a snippet),
// and escaped Markdown when it is free text (a message, a reason, a title):
// nothing a repository holds renders as markup, and a copied token stays
// exact.
public static class MarkdownReport
{
    // `showSourceSnippets` names whether the report may read and print the matched source
    // line of a finding (default true, the report every gate writes today). A gate whose
    // findings must never carry the text they found - the opsec gate, whose matched line is
    // exactly the leak the gate exists to stop - turns it off, and no snippet is read from
    // the working tree and none printed for any finding of the run.
    public static string Render(CheckReport report, string repositoryRoot, int maxLocationsPerRule = 5, string toolName = "sy11a-lint", bool showSourceSnippets = true)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(toolName);
        StringBuilder sb = new();

        AppendStatusHeader(sb, report, toolName);
        AppendSettings(sb, report.Sections?.Settings);
        AppendRunInfo(sb, report.Run);
        AppendProblems(sb, report.Problems);

        if (report.Findings.Count > 0)
        {
            List<Finding> gateFindings = [.. report.Findings.Where(f => !IsNote(f))];
            List<Finding> notes = [.. report.Findings.Where(f => IsNote(f))];
            if (gateFindings.Count > 0)
            {
                AppendRuleSections(sb, report, gateFindings, repositoryRoot, maxLocationsPerRule, showSourceSnippets);
            }

            if (notes.Count > 0)
            {
                _ = sb.AppendLine();
                _ = sb.AppendLine("## Report only (does not fail the gate)");
                AppendRuleSections(sb, report, notes, repositoryRoot, maxLocationsPerRule, showSourceSnippets);
            }
        }

        AppendBulletSection(sb, "## Advisory (not gated)", report.Sections?.Advisory, static (b, signal) => AppendAdvisorySignal(b, signal));
        AppendBulletSection(sb, "## Not checked", report.Sections?.NotChecked, static (b, rule) => AppendNotCheckedRule(b, rule));

        return sb.ToString();
    }

    // The settings that differ from their default (decision 0010): one line
    // per setting, right under the status header. Nothing when the report
    // carries no settings.
    private static void AppendSettings(StringBuilder sb, IReadOnlyList<ReportSetting>? settings)
    {
        if (settings is not { Count: > 0 })
        {
            return;
        }

        foreach (ReportSetting setting in settings)
        {
            _ = sb.Append("- setting: ");
            _ = sb.Append(ShownText.Markdown(setting.HeaderLine));
            _ = sb.AppendLine(" (sy11a-analyzers.json)");
        }
    }

    private static void AppendAdvisorySignal(StringBuilder sb, AdvisorySignal signal)
    {
        _ = sb.Append(signal.Kind);
        if (signal.Path is not null)
        {
            _ = sb.Append(' ');
            _ = sb.Append(ShownText.CodeSpan(signal.Path));
            if (signal.Line > 0)
            {
                _ = sb.Append(':');
                _ = sb.Append(signal.Line);
            }
        }
        _ = sb.Append(": ");
        _ = sb.AppendLine(ShownText.Markdown(signal.Message));
        if (string.IsNullOrWhiteSpace(signal.Detail))
        {
            return;
        }

        _ = sb.Append("  ");
        _ = sb.AppendLine(ShownText.MarkdownBlockLine(signal.Detail));
    }

    private static void AppendNotCheckedRule(StringBuilder sb, NotCheckedRule rule)
    {
        _ = sb.Append(ShownText.CodeSpan(rule.RuleId));
        _ = sb.Append(": ");
        _ = sb.AppendLine(ShownText.Markdown(rule.Reason));
    }

    private static void AppendBulletSection<T>(StringBuilder sb, string heading, IReadOnlyList<T>? items, Action<StringBuilder, T> appendItem)
    {
        if (items is not { Count: > 0 })
        {
            return;
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine(heading);
        foreach (T item in items)
        {
            _ = sb.Append("- ");
            appendItem(sb, item);
        }
    }

    private static bool IsNote(Finding finding) => string.Equals(finding.Level, "note", StringComparison.Ordinal);

    private static void AppendStatusHeader(StringBuilder sb, CheckReport report, string toolName)
    {
        if (report.Status is CheckStatus.Error)
        {
            _ = sb.Append(toolName);
            _ = sb.Append(": could not check");
        }
        else if (report.Status is CheckStatus.NothingAffected)
        {
            _ = sb.Append(toolName);
            _ = sb.Append(": nothing affected");
        }
        else if (report.Status is CheckStatus.Clean)
        {
            _ = sb.Append(toolName);
            _ = sb.Append(": clean");
        }
        else
        {
            _ = sb.Append(toolName);
            _ = sb.Append(": ");
            _ = sb.Append(report.Findings.Count);
            _ = sb.Append(report.Findings.Count is 1 ? " finding" : " findings");
            _ = sb.Append(" in ");
            _ = sb.Append(report.Rules.Count);
            _ = sb.Append(report.Rules.Count is 1 ? " rule" : " rules");
        }
        _ = sb.AppendLine();
    }

    private static void AppendRunInfo(StringBuilder sb, CheckRunInfo? run)
    {
        if (run is null)
        {
            return;
        }

        if (string.Equals(run.Mode, "affected", StringComparison.Ordinal))
        {
            AppendAffectedSection(sb, run);
        }
        else if (run.FullReason is not null)
        {
            _ = sb.Append("full: ");
            _ = sb.Append(ShownText.CodeSpan(run.FullReason));
            _ = sb.AppendLine(" changed");
        }
        AppendBuildSeconds(sb, run);
        AppendSandbox(sb, run);
        AppendHttpCache(sb, run);
        AppendOtherConfigurations(sb, run);
    }

    // Per operator ruling 2026-10-16: other-configuration builds are
    // listed, not gated. The list appears below the build duration when any
    // row exists, one line per row.
    private static void AppendOtherConfigurations(StringBuilder sb, CheckRunInfo run)
    {
        if (run.OtherConfigurations is not { Count: > 0 })
        {
            return;
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine("other configurations (listed, not gated):");
        foreach (RunOtherConfiguration row in run.OtherConfigurations)
        {
            _ = sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"- {ShownText.CodeSpan(row.Name)} ({ShownText.CodeSpan(row.Configuration)}) {ShownText.CodeSpan(row.Path)}");
        }
    }

    private static void AppendBuildSeconds(StringBuilder sb, CheckRunInfo run)
    {
        if (run.BuildSeconds is null)
        {
            return;
        }
        _ = sb.Append("build: ");
        _ = sb.Append(run.BuildSeconds.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        _ = sb.AppendLine(" s");
    }

    // The sandbox line (decision 0009): the gate says what shape of build it
    // ran, on its own line right after the build duration. "bwrap" on Linux
    // (the sandboxed build), "none (platform)" on the others (the build
    // runs unsandboxed; the report carries this so the consumer can see
    // why the trust check was the only layer on a non-Linux run). Null:
    // no sandbox line at all (the byte-identical output the orchestrator
    // relies on).
    private static void AppendSandbox(StringBuilder sb, CheckRunInfo run)
    {
        if (run.Sandbox is null)
        {
            return;
        }

        _ = sb.Append("sandbox: ");
        _ = sb.AppendLine(run.Sandbox);
    }

    // The warm http-cache's shape note (R2', #1033): "overlay" or
    // "fallback", on its own line right after the sandbox line, when the
    // run's restore prepared a per-run cover for the warm cache. Null - a
    // cold or partial host's covering throwaway of the three, an
    // unsandboxed run - prints no line at all (the byte-identical output
    // the orchestrator relies on).
    private static void AppendHttpCache(StringBuilder sb, CheckRunInfo run)
    {
        if (run.HttpCache is null)
        {
            return;
        }

        _ = sb.Append("http-cache: ");
        _ = sb.AppendLine(run.HttpCache);
    }

    private static void AppendAffectedSection(StringBuilder sb, CheckRunInfo run)
    {
        string baseRef = run.BaseRef ?? string.Empty;
        string baseSha = run.BaseSha ?? string.Empty;
        string shortSha = baseSha.Length >= 7 ? baseSha[..7] : baseSha;
        int changedFilesCount = run.ChangedFiles?.Count ?? 0;
        _ = sb.Append("affected: ");
        _ = sb.Append(run.SelectedProjects?.Count ?? 0);
        _ = sb.Append(" project(s) vs ");
        _ = sb.Append(ShownText.CodeSpan(baseRef));
        _ = sb.Append(" (");
        _ = sb.Append(shortSha);
        _ = sb.Append("), ");
        _ = sb.Append(changedFilesCount);
        _ = sb.Append(changedFilesCount is 1 ? " changed file" : " changed files");
        _ = sb.AppendLine();
        if (run.FullReason is not null)
        {
            _ = sb.Append("full: ");
            _ = sb.Append(ShownText.CodeSpan(run.FullReason));
            _ = sb.AppendLine(" changed");
        }
        if (run.SelectedProjects is null)
        {
            return;
        }
        foreach (RunProject p in run.SelectedProjects)
        {
            _ = sb.Append("- ");
            _ = sb.Append(ShownText.CodeSpan(p.Name));
            _ = sb.Append(" (");
            if (string.Equals(p.Reason, "changed", StringComparison.Ordinal))
            {
                _ = sb.Append("changed");
            }
            else if (!string.IsNullOrEmpty(p.Via))
            {
                _ = sb.Append("via ");
                _ = sb.Append(ShownText.CodeSpan(p.Via));
            }
            else
            {
                _ = sb.Append(ShownText.Markdown(p.Reason));
            }
            _ = sb.AppendLine(")");
        }
    }

    private static void AppendProblems(StringBuilder sb, IReadOnlyList<ToolProblem> problems)
    {
        if (problems.Count is 0)
        {
            return;
        }
        _ = sb.AppendLine();
        foreach (ToolProblem p in problems)
        {
            _ = sb.Append(p.Id);
            _ = sb.Append(": ");
            ShownText.AppendMarkdownLines(sb, p.Message);
        }
    }

    private static void AppendRuleSections(StringBuilder sb, CheckReport report, IReadOnlyList<Finding> findings, string repositoryRoot, int maxLocationsPerRule, bool showSourceSnippets)
    {
        Dictionary<string, RuleInfo> ruleById = [with(StringComparer.Ordinal)];
        foreach (RuleInfo r in report.Rules)
        {
            ruleById[r.Id] = r;
        }

        IOrderedEnumerable<IGrouping<string, Finding>> byRule = findings
            .GroupBy(f => f.RuleId, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal);

        foreach (IGrouping<string, Finding>? group in byRule)
        {
            AppendRuleSection(sb, group.Key, group, ruleById, repositoryRoot, maxLocationsPerRule, showSourceSnippets);
        }
    }

    private static void AppendRuleSection(StringBuilder sb, string ruleId, IGrouping<string, Finding> group,
        Dictionary<string, RuleInfo> ruleById, string repositoryRoot, int maxLocationsPerRule, bool showSourceSnippets)
    {
        RuleInfo? rule = ruleById.GetValueOrDefault(ruleId);
        string title = rule?.Title ?? ruleId;

        _ = sb.AppendLine();
        _ = sb.Append("## ");
        _ = sb.Append(ShownText.CodeSpan(ruleId));
        _ = sb.Append(": ");
        _ = sb.AppendLine(EscapeClosingSequence(ShownText.Markdown(title)));

        AppendRuleBody(sb, rule);

        List<Finding> locations = [.. group];
        int shown = Math.Min(maxLocationsPerRule, locations.Count);
        for (int i = 0; i < shown; i++)
        {
            AppendLocation(sb, locations[i], repositoryRoot, showSourceSnippets);
        }
        if (locations.Count == shown)
        {
            return;
        }
        AppendOverflowSummary(sb, locations, shown);
    }

    // A heading that ends with a run of '#'s loses that run: a Markdown
    // reader takes it for the closing sequence of the heading and drops it.
    // The first '#' of the run gets a backslash before it, so the reader
    // shows the run as the text of the title.
    private static string EscapeClosingSequence(string escaped)
    {
        int end = escaped.Length;
        while (end > 0 && escaped[end - 1] is '#')
        {
            end--;
        }

        if (end == escaped.Length)
        {
            return escaped;
        }

        return escaped.Insert(end, "\\");
    }

    private static void AppendRuleBody(StringBuilder sb, RuleInfo? rule)
    {
        if (rule?.Why is { Length: > 0 } why)
        {
            _ = sb.Append("Why: ");
            _ = sb.AppendLine(why);
            AppendSnippet(sb, "Not: ", rule.Not);
            AppendSnippet(sb, "Do: ", rule.Do);
        }
        else if (rule?.FullDescription is { } fd && !string.IsNullOrWhiteSpace(fd))
        {
            ShownText.AppendMarkdownBlock(sb, fd);
        }
        AppendHelpUri(sb, rule);
    }

    private static void AppendHelpUri(StringBuilder sb, RuleInfo? rule)
    {
        if (rule?.HelpUri is not { } hu)
        {
            return;
        }
        _ = sb.AppendLine(ShownText.CodeSpan(hu.OriginalString));
    }

    private static void AppendLocation(StringBuilder sb, Finding f, string repositoryRoot, bool showSourceSnippets)
    {
        _ = sb.Append("- ");
        if (string.IsNullOrEmpty(f.Path) && f.Projects.Count > 0)
        {
            _ = sb.AppendJoin(", ", f.Projects.Select(name => ShownText.CodeSpan(name)));
            _ = sb.Append(" (project): ");
            ShownText.AppendMarkdownLines(sb, f.Message);
            AppendFixLine(sb, f);
            return;
        }

        if (string.IsNullOrEmpty(f.Path))
        {
            string? subject = f.Details?.Subject;
            if (subject is null)
            {
                // No location and no project: the message alone is the finding; a bare
                // "- :0:" would name a position that does not exist.
                ShownText.AppendMarkdownBlock(sb, f.Message);
                AppendFixLine(sb, f);
                return;
            }

            _ = sb.Append(ShownText.CodeSpan(subject));
            if (f.StartLine > 0)
            {
                _ = sb.Append(':');
                _ = sb.Append(f.StartLine);
            }
            _ = sb.Append(": ");
            ShownText.AppendMarkdownLines(sb, f.Message);
            AppendFixLine(sb, f);
            return;
        }

        string? baseId = f.Details?.PathBaseId;
        _ = sb.Append(ShownText.CodeSpan(LocationPath(f)));
        if (baseId is null || f.StartLine > 0)
        {
            // A finding without a base keeps its `:0` (Arch and Lint emit
            // line-0 findings); one under another base carries no line
            // half the time, and `:0` would name a position it has not.
            _ = sb.Append(':');
            _ = sb.Append(f.StartLine);
        }

        _ = sb.Append(": ");
        ShownText.AppendMarkdownLines(sb, f.Message);

        if (baseId is null && showSourceSnippets)
        {
            // Only a repository-relative path can be read under the root;
            // a based finding's path lives under another base. A report
            // that shows no source snippets never reads the file at all.
            AppendSnippetIfAvailable(sb, repositoryRoot, f);
        }

        AppendFixLine(sb, f);
    }

    // A finding that names a base besides the repository (a host finding,
    // relative to the dotnet root) shows that base in front of the path, so
    // a reader sees the finding is not about a repository file.
    private static string LocationPath(Finding f)
    {
        string? baseId = f.Details?.PathBaseId;
        return baseId is null ? f.Path : baseId + "/" + f.Path;
    }

    private static void AppendFixLine(StringBuilder sb, Finding f)
    {
        FindingDetails? details = f.Details;
        if (details is null || string.IsNullOrEmpty(details.FixCommand))
        {
            return;
        }

        _ = sb.Append("  fix (");
        _ = sb.Append(string.IsNullOrEmpty(details.FixSafety) ? "unrated" : details.FixSafety);
        _ = sb.Append("): ");
        _ = sb.Append(ShownText.CodeSpan(details.FixCommand));
        if (details.FixSharedRef is true)
        {
            _ = sb.Append(" (touches what is already shared)");
        }
        _ = sb.AppendLine();
    }

    private static void AppendSnippetIfAvailable(StringBuilder sb, string repositoryRoot, Finding f)
    {
        string? snippet = TryReadSnippet(repositoryRoot, f.Path, f.StartLine);
        if (snippet is null)
        {
            return;
        }
        string code = ShownText.CodeSpan(ShownText.Of(snippet));
        if (code.Length is 0)
        {
            return;
        }

        _ = sb.Append("    ");
        _ = sb.AppendLine(code);
    }

    private static void AppendOverflowSummary(StringBuilder sb, List<Finding> locations, int shown)
    {
        List<Finding> rest = [.. locations.Skip(shown)];
        List<string> files = [.. rest.Select(f => ShownText.Clean(LocationPath(f)))
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(p => ShownText.CodeSpan(p)),];
        _ = sb.Append('+');
        _ = sb.Append(rest.Count);
        _ = sb.Append(" more in ");
        _ = sb.AppendJoin(", ", files);
        _ = sb.AppendLine();
    }

    private static void AppendSnippet(StringBuilder sb, string label, string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return;
        }
        if (code.Contains('\n', StringComparison.Ordinal))
        {
            _ = sb.Append(label.TrimEnd());
            _ = sb.AppendLine();
            foreach (string line in code.Split('\n'))
            {
                _ = sb.Append("    ");
                _ = sb.AppendLine(line);
            }
        }
        else
        {
            _ = sb.Append(label);
            _ = sb.Append('`');
            _ = sb.Append(code);
            _ = sb.AppendLine("`");
        }
    }

    private static string? TryReadSnippet(string repositoryRoot, string relativePath, int line)
    {
        if (line <= 0)
        {
            return null;
        }

        try
        {
            string fullPath = PathHelper.CombineUnderRoot(repositoryRoot, relativePath);
            if (!File.Exists(fullPath))
            {
                return null;
            }

            using StreamReader reader = new(fullPath);
            for (int i = 1; i < line; i++)
            {
                if (reader.ReadLine() is null)
                {
                    return null;
                }
            }
            string? actual = reader.ReadLine();
            return actual?.Trim();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
        catch (System.Security.SecurityException) { return null; }
    }
}