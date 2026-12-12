namespace Sy11a.Docs.Repository;

// The classifier of the AI items (case 0009 R-035): it names the collection
// a tracked path belongs to, by path patterns only, except for the skills:
// their directories are the directories that hold a tracked `SKILL.md`. The
// patterns are the same for every layout, so a repository is read the same
// way whatever its habits are (the table of the plan of case 0009).
//
// The order of the patterns is the order of that table: the first pattern
// that matches wins, so a path that fits two patterns takes the earlier
// collection.
internal static class AiItemClassifier
{
    // The collection of the path. The path is a tracked path of the
    // repository, with '/' between the segments, and every comparison is
    // ordinal: the same path is the same collection on every system.
    //
    // The knowledge root may be null: a repository without one has no
    // knowledge collection, and the orphan signal of R-084 does not run
    // (R-033).
    //
    // The skill directories are the directories that hold a tracked
    // `SKILL.md`: the files under them are the files of the skill, at any
    // depth (R-035).
    public static AiCollection Classify(string path, string? knowledgeRoot, IReadOnlySet<string> skillDirectories)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(skillDirectories);

        string name = RepositoryPaths.FileName(path);

        return Personal(path, name)
            ?? Runtime(path)
            ?? Entry(name)
            ?? Harness(path)
            ?? Skill(path, name, skillDirectories)
            ?? LeanWorkerNote(path)
            ?? Config(path)
            ?? Records(path, name)
            ?? State(path)
            ?? Memory(name)
            ?? Knowledge(path, knowledgeRoot)
            ?? AiCollection.None;
    }

    // The directories of the skills of the repository: the directory of
    // every tracked `SKILL.md`. A `SKILL.md` at the root of the repository
    // gives the root itself, and the root is not a skill directory: a root
    // `SKILL.md` classifies only itself, and the files beside it are not
    // files of a skill (the classifier leaves the root out, though the
    // root holds every path). Were the root a skill directory, every file
    // of the repository would be a file of the skill, and every repository
    // would be made of AI items (R-005).
    //
    // The paths are the tracked paths of the repository, with '/' between
    // the segments, and every comparison is ordinal: the same paths give
    // the same directories on every system (R-035).
    public static IReadOnlySet<string> SkillDirectories(IEnumerable<string> trackedPaths)
    {
        ArgumentNullException.ThrowIfNull(trackedPaths);

        HashSet<string> directories = [with(StringComparer.Ordinal)];

        foreach (string path in trackedPaths)
        {
            if (RepositoryPaths.FileName(path) is "SKILL.md")
            {
                directories.Add(RepositoryPaths.DirectoryOf(path));
            }
        }

        return directories;
    }

    // The per-user files of a repository: they must not be tracked (R-061).
    private static AiCollection? Personal(string path, string name)
    {
        return name switch
        {
            "CLAUDE.local.md" => AiCollection.ClaudeLocal,
            _ when path is ".claude/settings.local.json" => AiCollection.PersonalConfig,
            _ => null,
        };
    }

    // The runtime files of the lean-worker, the list of the plan of the
    // case: the runs, the inbox, the system prompts and the ledger. They
    // must not be tracked (R-061).
    private static AiCollection? Runtime(string path)
    {
        return path switch
        {
            ".lean-worker/runs.jsonl" => AiCollection.Runtime,
            _ when IsUnder(path, ".lean-worker/runs")
                || IsUnder(path, ".lean-worker/inbox")
                || IsUnder(path, ".lean-worker/system") => AiCollection.Runtime,
            _ => null,
        };
    }

    // The entry files of a directory: the root and every nested directory
    // (R-020, R-022).
    //
    // The `CONTEXT.md` is an entry file of opencode alone: no rule of
    // Claude Code reads it (ruling of the review 2026-10-28, #949).
    private static AiCollection? Entry(string name)
    {
        return name switch
        {
            "AGENTS.md" or "CLAUDE.md" or EntryNames.ContextMd => AiCollection.EntryFile,
            _ => null,
        };
    }

    // The files of the harness: the rules, the agents and the commands
    // (R-035).
    private static AiCollection? Harness(string path)
    {
        return path switch
        {
            _ when IsMarkdownUnder(path, ".claude/rules") => AiCollection.Rule,
            _ when IsMarkdownChild(path, ".claude/agents") => AiCollection.Agent,
            _ when IsMarkdownChild(path, ".claude/commands") => AiCollection.Command,
            _ => null,
        };
    }

    // A skill: `SKILL.md` and the files of the directory that holds it
    // (R-035, R-041, R-042). The classifier sees one path at a time, so
    // the directories of the skills come with it: the set of the
    // directories that hold a tracked `SKILL.md`. A file under one of them
    // is a file of the skill, at any depth.
    //
    // The root of the repository is left out: the root holds every path,
    // and a root `SKILL.md` classifies only itself (R-005).
    private static AiCollection? Skill(string path, string name, IReadOnlySet<string> skillDirectories)
    {
        if (name is "SKILL.md")
        {
            return AiCollection.Skill;
        }

        foreach (string directory in skillDirectories)
        {
            if (directory.Length is 0)
            {
                // The root of the repository: it is not a skill directory.
                continue;
            }

            if (IsUnder(path, directory))
            {
                return AiCollection.Skill;
            }
        }

        return null;
    }

    // A note of the lean-worker at the top of `.lean-worker/` (R-035).
    private static AiCollection? LeanWorkerNote(string path)
    {
        return path switch
        {
            _ when IsMarkdownChild(path, ".lean-worker") => AiCollection.LeanWorkerNote,
            _ => null,
        };
    }

    // The committed AI config (R-060): it must parse as JSON, and the
    // commands in it must not name a machine path (R-062, R-063).
    private static AiCollection? Config(string path)
    {
        return path switch
        {
            ".claude/settings.json" => AiCollection.Config,
            ".mcp.json" => AiCollection.Config,
            "opencode.json" => AiCollection.Config,
            _ when IsChild(path, ".lean-worker") && path.EndsWith(".json", StringComparison.Ordinal) => AiCollection.Config,
            _ => null,
        };
    }

    // The records of the repository (R-035, R-043): the decisions and the
    // cases. The plan of a case has a limit of its own.
    private static AiCollection? Records(string path, string name)
    {
        return path switch
        {
            _ when IsMarkdownUnder(path, "docs/decisions") || IsMarkdownUnder(path, "docs/adr") => AiCollection.Decision,
            _ when name is "plan.md" && IsUnder(path, "docs/cases") => AiCollection.CasePlan,
            _ when IsMarkdownUnder(path, "docs/cases") => AiCollection.Case,
            _ => null,
        };
    }

    // The handoff and the journal (R-035, R-041, R-043): the handoff has a
    // limit of its own, the journal is session state and has none.
    private static AiCollection? State(string path)
    {
        return path switch
        {
            _ when IsMarkdownUnder(path, "docs/handoff") => AiCollection.Handoff,
            _ when IsUnder(path, "docs/journal") => AiCollection.Journal,
            _ => null,
        };
    }

    // The memory of a harness: a tracked `MEMORY.md`, an AI item; the
    // harness reads its memory from the machine (R-115), so it is not in
    // a start set unless an import or a rule loads it (R-040).
    private static AiCollection? Memory(string name)
    {
        return name switch
        {
            "MEMORY.md" => AiCollection.Memory,
            _ => null,
        };
    }

    // The knowledge of the repository (R-033, R-035, R-084): the Markdown
    // files under the knowledge root.
    private static AiCollection? Knowledge(string path, string? knowledgeRoot)
    {
        if (knowledgeRoot is null)
        {
            return null;
        }

        return path switch
        {
            _ when IsMarkdownUnder(path, KnowledgeRoot.DirectoryOf(knowledgeRoot)) => AiCollection.Knowledge,
            _ => null,
        };
    }

    // True when the path is inside the directory: it starts with the name
    // of the directory and a separator. The empty directory is the root of
    // the repository, and the root holds every path.
    private static bool IsUnder(string path, string directory)
        => directory.Length is 0 || path.StartsWith(directory + "/", StringComparison.Ordinal);

    // True when the path is a direct child of the directory: the file sits
    // in the directory itself, not in a directory below it. A child of the
    // root is a path that holds no '/'.
    private static bool IsChild(string path, string directory)
    {
        if (directory.Length is 0)
        {
            return path.LastIndexOf('/', StringComparison.Ordinal) < 0;
        }

        return IsUnder(path, directory) && path.LastIndexOf('/', StringComparison.Ordinal) == directory.Length;
    }

    // True when the path is a Markdown file inside the directory.
    private static bool IsMarkdownUnder(string path, string directory)
        => IsUnder(path, directory) && path.EndsWith(".md", StringComparison.Ordinal);

    // True when the path is a Markdown file in the directory itself.
    private static bool IsMarkdownChild(string path, string directory)
        => IsChild(path, directory) && path.EndsWith(".md", StringComparison.Ordinal);
}
