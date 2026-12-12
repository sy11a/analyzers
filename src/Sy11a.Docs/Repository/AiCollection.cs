namespace Sy11a.Docs.Repository;

// The collections of AI items (case 0009 R-035): the role a tracked file
// plays in the AI layer of a repository. The collection of a file decides
// which rule reads it, which limit applies to it, and whether it is a
// record, a note of the harness or a file that must not be tracked at all.
internal enum AiCollection
{
    // The file is not an AI item: the gate leaves it alone (R-035).
    None,

    // The entry file of a directory, `AGENTS.md`, `CLAUDE.md` or
    // `CONTEXT.md`, at the root or nested (R-020, R-022, R-035).
    //
    // The `CONTEXT.md` is an entry file of opencode alone: no rule of
    // Claude Code reads it (ruling of the review 2026-10-28, #949).
    EntryFile,

    // `CLAUDE.local.md`, the per-user file of Claude Code: it must not be
    // tracked (R-061) and it turns off the fallback to `AGENTS.md` (R-021).
    ClaudeLocal,

    // A rule of `.claude/rules/` (R-035, R-040, R-041).
    Rule,

    // A skill: `SKILL.md` and the files of the directory that holds it
    // (R-035, R-041, R-042).
    Skill,

    // An agent definition of `.claude/agents/` (R-035, R-041).
    Agent,

    // A command of `.claude/commands/` (R-035).
    Command,

    // A note of the lean-worker at the top of `.lean-worker/`, such as the
    // project file a repository may share (R-035).
    LeanWorkerNote,

    // The committed AI config: `.claude/settings.json`, `.mcp.json`,
    // `opencode.json` and the `.lean-worker/*.json` files (R-060).
    Config,

    // A runtime file of the lean-worker: it must not be tracked (R-061).
    Runtime,

    // The per-user config `.claude/settings.local.json`: it must not be
    // tracked (R-061).
    PersonalConfig,

    // A Markdown file under the knowledge root (R-033, R-035, R-084).
    Knowledge,

    // A decision record, under `docs/decisions/` or `docs/adr/`
    // (R-035, R-043).
    Decision,

    // A case file, under `docs/cases/` (R-035, R-043).
    Case,

    // The plan of a case, `docs/cases/**/plan.md`: it has a limit of its
    // own (R-043).
    CasePlan,

    // A handoff file, under `docs/handoff/` (R-035, R-041).
    Handoff,

    // A tracked `MEMORY.md`, an AI item: the harness reads its memory
    // from the machine (R-115), so it is not in a start set unless an
    // import or a rule loads it (R-040).
    Memory,

    // A journal, under `docs/journal/`: the session state of a repository,
    // not a record, so it is not size-checked (R-043).
    Journal,
}
