using System.Globalization;
using System.Text;
using Sy11a.Docs.Repository;
using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// SYD0004, the hard cut-offs of the harnesses (case 0009 R-042).
//
// Codex cuts the chain of the `AGENTS.md` files at 32 KiB, and Claude Code
// cuts an on-demand file at 40,000 characters. The part of a file past the
// cut never reaches the session, and no warning of the harness says so.
//
// The chain of Codex holds the `AGENTS.md` of the root and the `AGENTS.md`
// of every directory above a directory, from the root to the leaf. A
// `CLAUDE.md` is no part of it: Codex reads no `CLAUDE.md`.
//
// An on-demand file is a file that the harness reads when it needs it and
// not at the start of a session: a rule with a `paths:` frontmatter, the
// entry file of a directory below the root and the `CLAUDE.md` of a
// `.claude/` directory below the root.
//
// The cut-off of the description of a skill (1,536 characters) is R-050's,
// and it comes with the frontmatter rule in slice 12.
internal static class CutOffRule
{
    // The rule of the hard cut-offs.
    private const string RuleId = "SYD0004";

    // The bytes of the chain of the `AGENTS.md` files that Codex reads
    // (R-042): the setting `project_doc_max_bytes` of Codex, 32 KiB.
    public const int CodexChainBytes = 32768;

    // The characters of an on-demand file that Claude Code reads (R-042):
    // the cut-off of Claude Code 2.1.309.
    public const int OnDemandCharacters = 40000;

    // The check of the hard cut-offs: the findings of the chain of Codex
    // and of the on-demand files of Claude Code.
    //
    // The chain of Codex and the on-demand files are two cut-offs of two
    // harnesses, and every finding of them is a SYD0004.
    //
    // The caller checks the arguments of the check and builds the sets:
    // the rule reads them and never changes them.
    public static async Task<IReadOnlyList<Finding>> CheckAsync(
        RepositorySnapshot snapshot,
        IReadOnlyDictionary<string, AiCollection> inventory,
        StartSets sets,
        CancellationToken ct)
    {
        return
        [
            .. await CodexFindingsAsync(snapshot, inventory, ct).ConfigureAwait(false),
            .. await OnDemandFindingsAsync(snapshot, inventory, sets, ct).ConfigureAwait(false),
        ];
    }

    // The findings of the chain of Codex: one finding per level the cut
    // falls in.
    private static async Task<IReadOnlyList<Finding>> CodexFindingsAsync(
        RepositorySnapshot snapshot,
        IReadOnlyDictionary<string, AiCollection> inventory,
        CancellationToken ct)
    {
        Dictionary<string, int> levels = [with(StringComparer.Ordinal)];

        foreach (string directory in EntryLevels.AgentsDirectories(inventory))
        {
            string path = EntryFiles.PathIn(directory, EntryFiles.AgentsMd);
            (_, ReadOnlyMemory<byte>? bytes) = await ResolvedFiles
                .ReadBytesAsync(snapshot, path, ct)
                .ConfigureAwait(false);

            // A link that points at no file of the repository counts no
            // bytes: Codex reads no file there either.
            levels[directory] = bytes?.Length ?? 0;
        }

        List<Finding> findings = [];

        foreach ((string directory, long total) in CodexChain.FirstOver(levels, CodexChainBytes))
        {
            string path = EntryFiles.PathIn(directory, EntryFiles.AgentsMd);
            findings.Add(DocsFinding.Create(RuleId, path, 1, 0, ChainMessage(directory, total, levels)));
        }

        return findings;
    }

    // The message of a chain that is past the cut-off: the size of the
    // chain, the cut-off it passes and the files of the chain, the root
    // first.
    private static string ChainMessage(string directory, long total, IReadOnlyDictionary<string, int> levels)
    {
        string path = EntryFiles.PathIn(directory, EntryFiles.AgentsMd);

        StringBuilder message = new();
        message.Append("the Codex AGENTS.md chain from the root to ")
            .Append(Sy11a.Gate.ShownText.Of(path))
            .Append(" is ")
            .Append(total.ToString(CultureInfo.InvariantCulture))
            .Append(" bytes, past the cut-off of ")
            .Append(CodexChainBytes.ToString(CultureInfo.InvariantCulture))
            .Append(" bytes (Codex project_doc_max_bytes); chain: ")
            .AppendJoin(", ", ChainFiles(directory, levels));

        return message.ToString();
    }

    // The files of the chain of the directory, the root first, with the
    // bytes of each of them.
    private static IReadOnlyList<string> ChainFiles(string directory, IReadOnlyDictionary<string, int> levels)
    {
        List<string> files = [];

        foreach (string level in CodexChain.Chain(levels, directory))
        {
            string path = EntryFiles.PathIn(level, EntryFiles.AgentsMd);
            files.Add(
                Sy11a.Gate.ShownText.Of(path)
                + " ("
                + levels[level].ToString(CultureInfo.InvariantCulture)
                + ")");
        }

        return files;
    }

    // The findings of the on-demand files: one finding per file that is
    // past the cut-off of the characters.
    //
    // A file that two candidates point at is one file: it is measured
    // once, and the finding names the first of the candidates in the
    // ordinal order of their paths.
    private static async Task<IReadOnlyList<Finding>> OnDemandFindingsAsync(
        RepositorySnapshot snapshot,
        IReadOnlyDictionary<string, AiCollection> inventory,
        StartSets sets,
        CancellationToken ct)
    {
        List<string> candidates = [.. OnDemandCandidates(snapshot, inventory, sets)];
        candidates.Sort(StringComparer.Ordinal);

        List<Finding> findings = [];
        HashSet<string> measured = [with(StringComparer.Ordinal)];

        foreach (string candidate in candidates)
        {
            (string? resolved, string? text) = await ResolvedFiles
                .ReadTextAsync(snapshot, candidate, ct)
                .ConfigureAwait(false);

            if (resolved is null || text is null)
            {
                // The path holds no file to read: a gitlink, a dangling
                // link or a link that leaves the repository.
                continue;
            }

            if (!measured.Add(resolved))
            {
                // The file is measured once: the two candidates that point
                // at it are one file.
                continue;
            }

            if (text.Length <= OnDemandCharacters)
            {
                continue;
            }

            findings.Add(DocsFinding.Create(RuleId, candidate, 1, 0, OnDemandMessage(candidate, text.Length)));
        }

        return findings;
    }

    // The candidates of the on-demand files: the rules with a `paths:`
    // frontmatter, the entry file of every level below the root and the
    // `CLAUDE.md` of a `.claude/` directory below the root.
    //
    // The entry file of the root and the `CLAUDE.md` of the root are no
    // on-demand files: they are part of the start set, and the budget of
    // the start set covers them (R-040). A rule with no `paths:`
    // frontmatter is part of the start set too, and a tracked
    // `MEMORY.md` is no file that the harness reads (R-115).
    private static IReadOnlyList<string> OnDemandCandidates(
        RepositorySnapshot snapshot,
        IReadOnlyDictionary<string, AiCollection> inventory,
        StartSets sets)
    {
        List<string> candidates = [.. sets.ScopedRules];

        foreach (string directory in EntryLevels.Directories(inventory))
        {
            if (directory.Length is 0)
            {
                // The entry file of the root is part of the start set.
                continue;
            }

            string? entry = EntryFiles.ClaudeEntry(snapshot, directory);
            if (entry is not null)
            {
                candidates.Add(entry);
            }
        }

        foreach (string projectFile in EntryLevels.ClaudeProjectFiles(inventory))
        {
            if (LevelOf(projectFile).Length is 0)
            {
                // The `CLAUDE.md` of the root is part of the start set.
                continue;
            }

            candidates.Add(projectFile);
        }

        return candidates;
    }

    // The level of a `CLAUDE.md` of a `.claude/` directory: the directory
    // that holds the `.claude/` directory. The `CLAUDE.md` of the root has
    // the root as its level.
    private static string LevelOf(string projectFile)
        => RepositoryPaths.DirectoryOf(RepositoryPaths.DirectoryOf(projectFile));

    // The message of an on-demand file that is past the cut-off: the
    // number of its characters and the cut-off of the harness.
    //
    // A character is a code unit of the text of the file: the harness
    // counts the characters it reads, and it reads no character past the
    // cut-off.
    private static string OnDemandMessage(string path, int characters)
    {
        return Sy11a.Gate.ShownText.Of(path)
            + " is "
            + characters.ToString(CultureInfo.InvariantCulture)
            + " characters, past the "
            + OnDemandCharacters.ToString(CultureInfo.InvariantCulture)
            + "-character cut-off of an on-demand file (Claude Code 2.1.309); the harness reads no character past it";
    }
}
