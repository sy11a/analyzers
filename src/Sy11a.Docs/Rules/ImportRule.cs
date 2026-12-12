using Sy11a.Docs.Repository;
using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// SYD0005, the `@` imports of every entry file (case 0009 R-030).
//
// Every entry file a Claude Code session may load is checked: the entry
// file of the root of the repository at the start of a session, the entry
// file of a directory below it when the session reaches that directory,
// and every tracked `<dir>/.claude/CLAUDE.md` without another `.claude`
// segment above it. The imports of an entry file are its closure, and the
// imports that do not resolve are findings.
//
// A level is a directory that holds a tracked `CLAUDE.md` or `AGENTS.md`.
// A `.claude/CLAUDE.md` is an entry of its own: its relative paths resolve
// from its `.claude/` directory. The other files under `.claude/` stay out.
//
// The entry file of a level may be a link that points at no file: SYD0001
// owns that finding when it reports the level, so this rule leaves it to
// SYD0001 (ruling of 2026-10-25, #774). Otherwise SYD0005 keeps the
// finding, so no broken entry passes. The project file of a level may be
// such a link too, and SYD0001 judges its form the same way (#736): the
// finding of its link belongs to SYD0001 when it reported the form of it.
//
// A finding that two levels find is one finding: the same file, the same
// place in it and the same rule.
internal static class ImportRule
{
    // The check of the imports of every entry file: the findings of the
    // closures of the levels.
    public static async Task<IReadOnlyList<Finding>> CheckAsync(
        RepositorySnapshot snapshot,
        ImportClosures closures,
        IReadOnlyDictionary<string, AiCollection> inventory,
        IReadOnlyList<string> linkFindingPaths,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(closures);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(linkFindingPaths);

        List<Finding> findings = [];

        foreach (string directory in EntryLevels.Directories(inventory))
        {
            string? entry = EntryFiles.ClaudeEntry(snapshot, directory);
            if (entry is null)
            {
                // A level with no entry file has no closure, and nothing
                // to check.
                continue;
            }

            ImportClosureResult closure = await closures
                .ForAsync(entry, ct)
                .ConfigureAwait(false);

            // The findings of the imports of the level. SYD0001 owns a
            // level's broken entry link only when it reported that link
            // itself; any other SYD0001 finding on the level leaves the
            // SYD0005 finding in place, so the message names the broken
            // link.
            findings.AddRange(closure.Findings);
            if (closure.EntryFinding is not null
                && !OwnsLinkFinding(EntryFiles.PathIn(directory, EntryFiles.ClaudeMd), linkFindingPaths)
                && !OwnsLinkFinding(EntryFiles.PathIn(directory, EntryFiles.AgentsMd), linkFindingPaths))
            {
                findings.Add(closure.EntryFinding);
            }
        }

        foreach (string entry in EntryLevels.ClaudeProjectFiles(inventory))
        {
            ImportClosureResult closure = await closures
                .ForAsync(entry, ct)
                .ConfigureAwait(false);

            // The findings of the imports of the entry file, and the
            // finding of a broken link of the entry file: the link of the
            // project file belongs to SYD0001 when it reported the form
            // of it (#736, #774).
            findings.AddRange(closure.Findings);
            if (closure.EntryFinding is not null && !OwnsLinkFinding(entry, linkFindingPaths))
            {
                findings.Add(closure.EntryFinding);
            }
        }

        return DistinctFindings(findings);
    }

    // True when SYD0001 reported the link of the path: the finding of the
    // link belongs to it, and this rule does not add its own (#774).
    private static bool OwnsLinkFinding(string path, IReadOnlyList<string> linkFindingPaths)
    {
        foreach (string linkFindingPath in linkFindingPaths)
        {
            if (string.Equals(linkFindingPath, path, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // The findings of the levels, each of them once: a finding that two
    // levels found is one finding, the same file, the same place in it
    // and the same rule. The message is not part of the key: it names
    // the entry of the level.
    private static IReadOnlyList<Finding> DistinctFindings(List<Finding> findings)
    {
        List<Finding> result = [];
        HashSet<(string Path, int StartLine, int StartColumn, string RuleId)> seen = [];

        foreach (Finding finding in findings)
        {
            if (seen.Add((finding.Path, finding.StartLine, finding.StartColumn, finding.RuleId)))
            {
                result.Add(finding);
            }
        }

        return result;
    }
}
