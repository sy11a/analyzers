using System.Globalization;
using Sy11a.Docs.Repository;
using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// SYD0001, the form of the entry files (case 0009 R-020, R-021, R-022).
//
// An entry-file pair is the tracked `CLAUDE.md` and `AGENTS.md` of one
// directory: the root of the repository and every directory below it that
// holds one of them (R-022). The pair is read from the git index and never
// from the disk: on a clone with core.symlinks=false the file on disk is
// nine bytes of text while the index still holds the link (S-1).
//
// A `CLAUDE.md` without an `AGENTS.md` beside it is a finding: Codex and
// opencode read `AGENTS.md` and not `CLAUDE.md`, so the instructions of the
// directory would reach Claude Code alone. With both files, the
// `CLAUDE.md` must be a symlink to `AGENTS.md` or a regular file whose only
// content is the line `@AGENTS.md`: two regular instruction files drift
// apart, and each harness reads its own.
//
// The project file of a directory has a second spelling: the `CLAUDE.md`
// of its `.claude/` directory, which Claude Code reads and falls back to
// no `AGENTS.md` beside (issue #736, the ruling of the maintainer,
// 2026-10-29). The spelling pairs with the `AGENTS.md` of the directory
// above the `.claude/` directory under the same two forms, with the
// paths adjusted: a symlink whose target is `../AGENTS.md`, or a regular
// file whose only content is the line `@../AGENTS.md`.
//
// A tracked `.claude` that is a symlink itself (`.claude -> shared/claude`)
// spells the file under its real path only: the linked spelling joins
// this mapping in the #781 follow-up.
//
// A symlink `AGENTS.md` counts as the entry file of its level only when
// it resolves, inside the repository, to a tracked regular file; otherwise
// it is a finding that names the target (ruling of the maintainer,
// 2026-10-24, #743).
//
// An `AGENTS.md` alone is valid, but the advisory signal `agents-md-alone`
// says that an untracked `CLAUDE.local.md` at that level turns off Claude
// Code's fallback to `AGENTS.md` (R-021). The signal stands only when the
// level holds no `CLAUDE.md` in either spelling: Claude Code reads the
// project file too and falls back to no `AGENTS.md` beside it (#736).
//
// The `CONTEXT.md` of a level that holds neither of the two other names
// as an entry file is the entry file of opencode alone (its third name,
// opencode v1.19.4): its symlink must resolve, and it stands in the pair
// rule on the other side — a `CONTEXT.md` with no `AGENTS.md` next to it
// is a finding, for Codex and Claude Code read no `CONTEXT.md` (ruling of
// the review 2026-10-28, #949).
//
// The two gates of a level read two truths, and they meet here: the
// branch of the rule tests the mode of the index, and the pass of the
// inventory tests the resolution. A broken earlier name owns the level —
// its finding is the only result of the level, and the pair rule does not
// fire for the `CONTEXT.md` behind it — while no other name of the level
// names a file, the `CONTEXT.md` behind it stays an item and a source,
// for opencode loads it (#906: a dangling link counts as missing).
//
// The levels are the directories the inventory of the AI items names
// (R-035): every directory that holds a tracked `CLAUDE.md`, `AGENTS.md`
// or `CONTEXT.md` whose entry of the index is a regular file or a
// symlink, and every directory that holds the second spelling of the
// project file. A gitlink and every other mode are not an entry file.
internal static class EntryFileRule
{
    // The rule of the entry-file form.
    private const string RuleId = "SYD0001";

    // The two forms a `CLAUDE.md` may have next to an `AGENTS.md`. They
    // carry the same words as the values of the setting `claudeMdForm`,
    // which narrows the forms the repository allows to one.
    private const string SymlinkFormName = "symlink";
    private const string PointerFormName = "pointer";

    // The check of the entry files of a repository: the findings of the
    // pairs that are in a form the rule does not allow, and the advisory
    // signals of the `AGENTS.md` files that stand alone.
    //
    // The `claudeMdForm` setting is `any`, `symlink` or `pointer`: it
    // narrows the forms the repository allows, and `any` allows both.
    public static async Task<EntryFileResult> CheckAsync(
        RepositorySnapshot snapshot,
        IReadOnlyDictionary<string, AiCollection> inventory,
        string claudeMdForm,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(claudeMdForm);

        List<Finding> findings = [];
        List<AdvisorySignal> advisory = [];
        List<string> linkPaths = [];

        // The directories are visited in the ordinal order of the directory,
        // so the report of a run does not depend on the order of the index.
        foreach (string directory in Directories(inventory, snapshot))
        {
            await CheckLevelAsync(snapshot, directory, claudeMdForm, findings, advisory, linkPaths, ct).ConfigureAwait(false);
        }

        return new EntryFileResult(findings, advisory, linkPaths);
    }

    // The check of one level: the link of its `AGENTS.md`, then the
    // `CONTEXT.md` of a level that holds neither of the two other names
    // as an entry file, then the pair of the two files or the advisory of
    // the `AGENTS.md` that stands alone.
    //
    // A level holds up to two spellings of the project file of Claude
    // Code: the `CLAUDE.md` of the directory itself and the `CLAUDE.md`
    // of its `.claude/` directory (#736). Claude Code loads both, so
    // each of them stands in the pair rule on its own.
    //
    // The `linkPaths` are the paths of the findings that are about a
    // symlink of an entry file: the other rule needs them to know that
    // SYD0001 owns the finding of the link.
    private static async Task CheckLevelAsync(
        RepositorySnapshot snapshot,
        string directory,
        string claudeMdForm,
        List<Finding> findings,
        List<AdvisorySignal> advisory,
        List<string> linkPaths,
        CancellationToken ct)
    {
        string claudePath = EntryFiles.PathIn(directory, EntryFiles.ClaudeMd);
        string projectPath = EntryFiles.ProjectPathIn(directory);
        string agentsPath = EntryFiles.PathIn(directory, EntryFiles.AgentsMd);

        _ = snapshot.TryGetEntry(claudePath, out IndexEntry? claude);
        _ = snapshot.TryGetEntry(projectPath, out IndexEntry? project);
        _ = snapshot.TryGetEntry(agentsPath, out IndexEntry? agents);

        bool hasAgents = EntryFiles.IsEntryFile(agents);
        bool hasClaude = EntryFiles.IsEntryFile(claude);
        bool hasProject = EntryFiles.IsEntryFile(project);

        // A broken `AGENTS.md` owns the level: its finding is the only result.
        if (await AddAgentsLinkFindingAsync(snapshot, agentsPath, agents, findings, linkPaths, ct).ConfigureAwait(false))
        {
            return;
        }

        // The entry file of the level is the third name of opencode when it
        // holds no file of the two other names in either spelling: the
        // `CONTEXT.md` is loaded by opencode alone, and its finding is the
        // only result of the level.
        if (!hasAgents && !hasClaude && !hasProject
            && await AddContextFindingAsync(snapshot, directory, findings, ct).ConfigureAwait(false))
        {
            return;
        }

        // An `AGENTS.md` alone is valid (R-020), but an untracked
        // `CLAUDE.local.md` at this level turns off the fallback of
        // Claude Code to it (R-021). A `CLAUDE.md` in either spelling
        // turns the fallback off the same way, so the signal stands only
        // when the level holds none of them.
        if (!hasClaude && !hasProject)
        {
            advisory.Add(AgentsAloneSignal(agentsPath));
            return;
        }

        if (!hasAgents)
        {
            AddNoAgentsFindings(claudePath, claude, projectPath, project, findings);
            return;
        }

        await ClaudePairFindingsAsync(snapshot, claudePath, claude, EntryFiles.ClaudeMd, EntryFiles.AgentsMd, claudeMdForm, findings, linkPaths, ct).ConfigureAwait(false);
        await ClaudePairFindingsAsync(snapshot, projectPath, project, EntryFiles.ClaudeProjectName, EntryFiles.ProjectPairTarget, claudeMdForm, findings, linkPaths, ct).ConfigureAwait(false);
    }

    // The finding of a spelling of the project file of a level that has no
    // `AGENTS.md`: the instructions of the level reach Claude Code alone,
    // for Codex and opencode read no `CLAUDE.md` of the level.
    //
    // The place is where the `AGENTS.md` of the pair stands: next to the
    // `CLAUDE.md` of the directory itself, and in the directory above the
    // `.claude/` directory of the project file.
    private static void AddNoAgentsFinding(string path, IndexEntry? entry, string name, string place, List<Finding> findings)
    {
        if (!EntryFiles.IsEntryFile(entry))
        {
            return;
        }

        findings.Add(DocsFinding.Create(RuleId, path, 1, 0, name + " has no AGENTS.md " + place + ": Codex and opencode do not read " + name));
    }

    // The findings of the two spellings of the project file of a level
    // that has no `AGENTS.md`: the instructions of the level reach
    // Claude Code alone, for Codex and opencode read no `CLAUDE.md` of
    // the level, in either spelling.
    private static void AddNoAgentsFindings(
        string claudePath,
        IndexEntry? claude,
        string projectPath,
        IndexEntry? project,
        List<Finding> findings)
    {
        AddNoAgentsFinding(claudePath, claude, EntryFiles.ClaudeMd, "next to it", findings);
        AddNoAgentsFinding(projectPath, project, EntryFiles.ClaudeProjectName, "in the directory above its .claude directory", findings);
    }

    // The finding of a broken `AGENTS.md` of the level: the finding goes
    // to the findings and the path of the link to the link paths, and
    // true is returned when the `AGENTS.md` is a symlink that names no
    // file of the repository.
    private static async Task<bool> AddAgentsLinkFindingAsync(
        RepositorySnapshot snapshot,
        string agentsPath,
        IndexEntry? agents,
        List<Finding> findings,
        List<string> linkPaths,
        CancellationToken ct)
    {
        if (agents is not { IsSymlink: true })
        {
            return false;
        }

        Finding? agentsFinding = await EntryLinkFindingAsync(snapshot, agentsPath, agents, EntryFiles.AgentsMd, ct).ConfigureAwait(false);
        if (agentsFinding is null)
        {
            return false;
        }

        findings.Add(agentsFinding);
        linkPaths.Add(agentsPath);
        return true;
    }

    // The finding of a level whose entry file is the `CONTEXT.md` alone:
    // the finding of a symlink that does not resolve, or the finding of
    // the pair rule for the third name. False when the level holds no
    // `CONTEXT.md` that is an entry file.
    //
    // The `CONTEXT.md` is the third name of opencode: it is loaded by
    // opencode alone, and its link must resolve as the link of an
    // `AGENTS.md` does (ruling of the review 2026-10-28, #949).
    private static async Task<bool> AddContextFindingAsync(
        RepositorySnapshot snapshot,
        string directory,
        List<Finding> findings,
        CancellationToken ct)
    {
        string contextPath = EntryFiles.PathIn(directory, EntryFiles.ContextMd);
        _ = snapshot.TryGetEntry(contextPath, out IndexEntry? context);
        if (!EntryFiles.IsEntryFile(context))
        {
            return false;
        }

        Finding? contextFinding = await EntryLinkFindingAsync(snapshot, contextPath, context, EntryFiles.ContextMd, ct).ConfigureAwait(false);
        if (contextFinding is not null)
        {
            findings.Add(contextFinding);

            // The path of the `CONTEXT.md` is no path of a link finding:
            // SYD0005 reads no `CONTEXT.md`, and no consumer of the paths
            // of the rule can match it.
            //
            // A broken `CONTEXT.md` is no entry file of the level: its
            // finding is the only result of the level.
            return true;
        }

        // The pair rule for the third name: Codex and Claude Code read no
        // `CONTEXT.md`, so the instructions of the level reach opencode
        // alone (ruling of the review 2026-10-28, #949).
        const string name = EntryFiles.ContextMd;
        findings.Add(DocsFinding.Create(
            RuleId,
            contextPath,
            1,
            0,
            name + " has no AGENTS.md next to it: Codex and Claude Code do not read " + name));
        return true;
    }

    // The advisory signal of an `AGENTS.md` that stands alone.
    //
    // The signal is about the file and not about a line of it: the line is
    // 0, which means that the signal names no line.
    //
    // The `CLAUDE.md` of the level may be a gitlink: it is no file of
    // the repository, and the message says that no `CLAUDE.md` file
    // is next to the `AGENTS.md`.
    private static AdvisorySignal AgentsAloneSignal(string agentsPath)
    {
        return new AdvisorySignal(
            Kind: "agents-md-alone",
            Path: agentsPath,
            Line: 0,
            Message: "AGENTS.md has no CLAUDE.md file next to it: an untracked CLAUDE.local.md at this level turns off Claude Code's fallback to AGENTS.md",
            Detail: null);
    }

    // The finding of an entry file that is a symlink and does not resolve
    // to a tracked regular file of the repository, or null when it does.
    //
    // A symlink entry file is the entry file of its level only when it
    // resolves inside the repository (ruling of the maintainer,
    // 2026-10-24, #743). A dangling link counts as missing for opencode
    // too, and the next name of the three is the entry file of opencode
    // (ruling of the review 2026-10-27, #906).
    private static async Task<Finding?> EntryLinkFindingAsync(
        RepositorySnapshot snapshot,
        string path,
        IndexEntry entry,
        string name,
        CancellationToken ct)
    {
        if (!entry.IsSymlink)
        {
            return null;
        }

        (bool namesFile, ResolvedFile resolved) = await EntryFiles
            .ResolveEntryAsync(snapshot, path, ct)
            .ConfigureAwait(false);
        if (namesFile)
        {
            return null;
        }

        return DocsFinding.Create(
            RuleId,
            path,
            1,
            0,
            name + " is a symlink, and " + SymlinkMessage.Of(resolved) + ": " + name + " is no entry file of this level");
    }

    // The findings of the pair of a level: the finding of the link of its
    // `CLAUDE.md` that names no `AGENTS.md`, and the finding of the form
    // of the pair that the rule does not allow.
    //
    // The name is the spelling of the file (`CLAUDE.md`, or
    // `.claude/CLAUDE.md` for the project file of the directory), and the
    // target is the `AGENTS.md` the spelling pairs with (`AGENTS.md`, or
    // `../AGENTS.md` for the project file).
    //
    // The pair is of one spelling of the project file and the `AGENTS.md`
    // of its level, and only when the index holds the spelling as a
    // file: a spelling the index holds as no entry file is no pair.
    private static async Task ClaudePairFindingsAsync(
        RepositorySnapshot snapshot,
        string claudePath,
        IndexEntry? claude,
        string name,
        string target,
        string claudeMdForm,
        List<Finding> findings,
        List<string> linkPaths,
        CancellationToken ct)
    {
        if (!EntryFiles.IsEntryFile(claude))
        {
            return;
        }

        string? linkMessage = await ClaudeLinkMessageAsync(snapshot, claude, name, target, ct).ConfigureAwait(false);
        if (linkMessage is not null)
        {
            findings.Add(DocsFinding.Create(RuleId, claudePath, 1, 0, linkMessage));
            linkPaths.Add(claudePath);
            return;
        }

        string? message = await PairMessageAsync(snapshot, claude, name, target, claudeMdForm, ct).ConfigureAwait(false);
        if (message is null)
        {
            return;
        }

        findings.Add(DocsFinding.Create(RuleId, claudePath, 1, 0, message));
    }

    // The finding of a `CLAUDE.md` that is a symlink whose target is not
    // exactly the `AGENTS.md` of its pair, or null when it is no symlink
    // or when its target is exactly that file.
    //
    // The target of the link is the content of the blob the index names,
    // read by the capped read of a target (#781): on a clone with
    // core.symlinks=false the file on disk holds the target as text
    // (S-1), a blob above the bound of a target is never held whole,
    // and a link that holds one is a finding of its own, for its
    // target is no `AGENTS.md` any harness follows.
    //
    // The target must be exactly the file the pair names: `./AGENTS.md`
    // and `AGENTS.md` for the project file name another file, and each
    // is a finding (ruling of the review 2026-10-24).
    private static async Task<string?> ClaudeLinkMessageAsync(
        RepositorySnapshot snapshot,
        IndexEntry claude,
        string name,
        string target,
        CancellationToken ct)
    {
        if (!claude.IsSymlink)
        {
            return null;
        }

        string? read = await snapshot.ReadLinkTargetAsync(claude, ct).ConfigureAwait(false);
        if (read is null)
        {
            return name + " is a symlink whose target is longer than "
                + RepositorySnapshot.MaxLinkTargetBytes.ToString("N0", CultureInfo.InvariantCulture)
                + " bytes or is no blob: the target must be exactly " + target;
        }

        return string.Equals(read, target, StringComparison.Ordinal)
            ? null
            : name + " is a symlink to '" + Sy11a.Gate.ShownText.Of(read) + "': the target must be exactly " + target;
    }

    // The finding of a `CLAUDE.md` that stands next to an `AGENTS.md`, or
    // null when the pair is in a form the rule allows.
    //
    // The form of the `CLAUDE.md` comes from the mode of the index: a
    // symlink whose target is exactly the `AGENTS.md` of its pair, a
    // regular file whose only content is the pointer line of its pair.
    // The caller passes a regular file or a symlink, so these are the
    // only two forms.
    private static async Task<string?> PairMessageAsync(
        RepositorySnapshot snapshot,
        IndexEntry claude,
        string name,
        string target,
        string claudeMdForm,
        CancellationToken ct)
    {
        if (claude.IsSymlink)
        {
            return NarrowingMessage(name, target, claudeMdForm, SymlinkFormName);
        }

        string text = await snapshot.ReadTextAsync(claude, ct).ConfigureAwait(false);
        PointerText shape = PointerForm.Classify(text, "@" + target);
        if (shape is PointerText.Other)
        {
            return name + " and AGENTS.md are both instruction files: Claude Code reads only " + name + ", opencode only AGENTS.md";
        }

        if (shape is PointerText.Empty)
        {
            return name + " is empty: make it a symlink to " + target + " or the single line @" + target;
        }

        return NarrowingMessage(name, target, claudeMdForm, PointerFormName);
    }

    // The finding of a form that the setting `claudeMdForm` does not
    // allow, or null when the form is allowed. The setting narrows the
    // forms to one: `any` allows both.
    private static string? NarrowingMessage(string name, string target, string claudeMdForm, string form)
    {
        bool narrowed = claudeMdForm is SymlinkFormName or PointerFormName;
        if (!narrowed || claudeMdForm == form)
        {
            return null;
        }

        return name + " is a " + form + " to " + target + ", and claudeMdForm allows only the " + claudeMdForm + " form";
    }

    // The directories of the levels: every directory that holds an entry
    // file and every directory whose `.claude/` directory holds the
    // second spelling of the project file (#736). The order is the
    // ordinal order of the directory.
    //
    // The levels come from the inventory of the AI items (R-035): a path
    // of the collection `AiCollection.EntryFile` whose entry of the index
    // is a regular file or a symlink. A gitlink and every other mode are
    // not an entry file.
    private static IReadOnlyList<string> Directories(
        IReadOnlyDictionary<string, AiCollection> inventory,
        RepositorySnapshot snapshot)
    {
        SortedSet<string> directories = [with(StringComparer.Ordinal)];

        foreach ((string path, AiCollection collection) in inventory)
        {
            if (collection is not AiCollection.EntryFile)
            {
                continue;
            }

            _ = snapshot.TryGetEntry(path, out IndexEntry? entry);
            if (!EntryFiles.IsEntryFile(entry))
            {
                // A gitlink and every other mode are not an entry file.
                continue;
            }

            // The level of the path: the directory of the file itself,
            // and the directory above the `.claude/` directory for the
            // project file. The other files under a `.claude` directory
            // name no level.
            string? level = LevelOf(path);
            if (level is not null)
            {
                _ = directories.Add(level);
            }
        }

        return [.. directories];
    }

    // The level of an entry file: the directory of the file, and the
    // directory above the `.claude/` directory for the `CLAUDE.md` that
    // is the second spelling of the project file of that directory
    // (#736).
    //
    // Null when the file names no level: the other files under a
    // `.claude` directory are files of the harness, and the project file
    // is the one `EntryFiles.IsProjectFile` names.
    private static string? LevelOf(string path)
    {
        string directory = RepositoryPaths.DirectoryOf(path);

        if (!RepositoryPaths.HasSegment(directory, ".claude"))
        {
            return directory;
        }

        return EntryFiles.IsProjectFile(path) ? RepositoryPaths.DirectoryOf(directory) : null;
    }
}
