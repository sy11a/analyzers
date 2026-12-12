using Sy11a.Gate;

namespace Sy11a.Docs.Rules;

// The rule table of `sy11a-docs` (case 0009 R-140): the ids SYD0001 to
// SYD0017 and the text the report shows for each of them (why / do / not,
// R-055 of case 0003). Every why names the harness behaviour or the measured
// cost behind the rule, as R-140 demands. `FullDescription` and `HelpUri`
// stay null until a later round needs them.
internal static class DocsRuleTable
{
    // The rules, in id order.
    public static IReadOnlyList<RuleInfo> All { get; } =
    [
        // R-020: the form of the entry files.
        new RuleInfo(
            Id: "SYD0001",
            Title: "entry-file form",
            FullDescription: null,
            HelpUri: null,
            Why: "Where both are regular files at one level, Claude Code reads only `CLAUDE.md` and opencode reads only `AGENTS.md`: two copies of the instructions that drift apart, and each harness gets different instructions without any sign of it; a `CLAUDE.md` alone is not read by Codex.",
            Do: "keep `AGENTS.md` as the instruction file, and make `CLAUDE.md` a symlink to `AGENTS.md` or a file whose only content is the line `@AGENTS.md` (the form `claudeMdForm` allows); the `@AGENTS.md` form survives a clone with `core.symlinks=false` (Windows), where a symlink becomes 9 bytes of text",
            Not: "// the root holds two regular instruction files\nCLAUDE.md   // the instructions of the repository, a second time\nAGENTS.md"),
        // R-041: the limit of a file of a collection.
        new RuleInfo(
            Id: "SYD0002",
            Title: "a file over its collection limit",
            FullDescription: null,
            HelpUri: null,
            Why: "Claude Code and opencode load a start-set file whole, with no size warning (loader lab), and every other file of a collection costs its size each time an agent reads it: a file over the limit of its collection costs its whole size in context every time it is loaded.",
            Do: "split the file into files of the same collection, or, when the file is within the ceiling of its collection, raise `fileLimits.<collection>` in `sy11a-analyzers.json` up to that ceiling",
            Not: "// AGENTS.md: 214 lines, 17 KiB, over the 200 line / 16 KiB limit of its collection"),
        // R-040: the session start set.
        new RuleInfo(
            Id: "SYD0003",
            Title: "a session start set over budget",
            FullDescription: null,
            HelpUri: null,
            Why: "A harness loads its whole start set at every session start; the corpus measured start sets of up to 323 KiB with no budget, and the report counts them at 0.38 Claude tokens per byte.",
            Do: "cut the start set below the budget, or raise `sessionBudgetBytes` for that harness within its range",
            Not: "// the Claude start set is 41 KiB, over the 32 KiB budget\nCLAUDE.md, .claude/rules/style.md, .claude/rules/testing.md"),
        // R-042: the hard cut-offs of the harnesses.
        new RuleInfo(
            Id: "SYD0004",
            Title: "a harness hard cut-off passed",
            FullDescription: null,
            HelpUri: null,
            Why: "The harness cuts a file off at a fixed size, and the part past the cut never reaches the session: the Codex `AGENTS.md` chain at 32 KiB, an on-demand file at 40,000 characters, a skill description at 1,536 characters.",
            Do: "shorten the file to the cut-off of its harness: the `AGENTS.md` chain, the on-demand file or the skill description",
            Not: "// .claude/rules/api.md, a rule with `paths:` frontmatter, is 40,001 characters: the harness reads it on demand and stops there"),
        // R-030: the `@` imports.
        new RuleInfo(
            Id: "SYD0005",
            Title: "an `@` import that does not resolve, leaves the repository or passes 4 hops",
            FullDescription: null,
            HelpUri: null,
            Why: "An import that resolves to nothing is skipped in silence, so the instructions it names never reach the session; an import that leaves the repository or lies more than four hops from the entry file is in no load set.",
            Do: "point the import at a file of the repository within four hops of the entry file, or write the text it stood for into the importing file",
            Not: "@docs/okf/glossary.md   // the file was renamed to docs/okf/terms.md"),
        // R-031: the Markdown links.
        new RuleInfo(
            Id: "SYD0006",
            Title: "a dead Markdown link or fragment",
            FullDescription: null,
            HelpUri: null,
            Why: "A link that resolves to nothing sends the agent to a file or a heading that is not there; replaying 81 real commits, 83% of the new broken references (links, paths, imports) a delete or rename caused were in files the diff did not touch.",
            Do: "point the link at the file that exists, or at its new path after a rename, and a fragment at a heading the target has; name a file of another repository as `<repo>:path`",
            Not: "[the glossary](docs/okf/glossary.md)   // the file was renamed to docs/okf/terms.md"),
        // R-051: the `instructions` entries of `opencode.json`.
        new RuleInfo(
            Id: "SYD0007",
            Title: "an `instructions` entry that matches nothing",
            FullDescription: null,
            HelpUri: null,
            Why: "opencode skips an entry that matches nothing in silence, with no log line at the default level: the start set stays as it was and the agent never gets the instructions the entry stood for.",
            Do: "correct the pattern of the entry so that it matches a tracked file, or drop the entry when the file it named is gone",
            Not: "\"instructions\": [\"docs/ai/legacy-*.md\"]   // no tracked file matches"),
        // R-034: the legacy and foreign AI homes.
        new RuleInfo(
            Id: "SYD0008",
            Title: "a new file in a legacy or foreign AI home",
            FullDescription: null,
            HelpUri: null,
            Why: "A file under a legacy home is in no start set, so the rules written there are never loaded and the repository keeps a second place where its instructions live.",
            Do: "move the file into the AI layer the harness reads (`AGENTS.md`, its imports or `.claude/rules/`); the files already tracked in the home stay, and the report shows them as the advisory signal `legacy-home`",
            Not: "docs/superpowers/agent-rules.md   // a new file under a legacy home"),
        // R-050: the frontmatter.
        new RuleInfo(
            Id: "SYD0009",
            Title: "frontmatter that does not parse or lacks a required key",
            FullDescription: null,
            HelpUri: null,
            Why: "The harness reads the frontmatter to decide what the file is: a skill is found by the `name` that matches its directory, an agent needs a `name` and a `description`, a rule is scoped by its `paths:` list. Frontmatter that does not parse carries none of them.",
            Do: "fix the YAML, and give the file the keys its harness requires",
            Not: "---\nname: Reviewer\n---\n// .claude/agents/reviewer.md: the description is missing"),
        // R-061: the tracked per-user and runtime files.
        new RuleInfo(
            Id: "SYD0010",
            Title: "a tracked per-user or runtime file",
            FullDescription: null,
            HelpUri: null,
            Why: "Claude Code loads `CLAUDE.local.md` as the user's private project instructions, and its mere presence turns off the `AGENTS.md` fallback (loader lab, Claude Code 2.1.309); a tracked copy of it, of `.claude/settings.local.json` or of a `.lean-worker/` runtime file reaches every clone and every other machine.",
            Do: "untrack the file and leave it on the machine that owns it",
            Not: "CLAUDE.local.md   // the per-user file of one machine, tracked\n.lean-worker/runs/2026-10-24/task.md   // the runtime file of one run, tracked"),
        // R-060: the committed AI config.
        new RuleInfo(
            Id: "SYD0011",
            Title: "committed AI config that does not parse",
            FullDescription: null,
            HelpUri: null,
            Why: "A harness reads its config as JSON and stops at the first syntax error: a committed `.claude/settings.json`, `.mcp.json`, `opencode.json` or `.lean-worker/*.json` that does not parse is not loaded, so the hooks, the MCP servers and the instructions it holds never reach the session.",
            Do: "fix the JSON so the file parses; a schema violation against the pinned harness schema is the advisory signal `schema`, not this rule",
            Not: "// .claude/settings.json: the trailing comma after the last hook\n{ \"hooks\": { \"PostToolUse\": [], }, }"),
        // R-062: the hook and MCP server commands.
        new RuleInfo(
            Id: "SYD0012",
            Title: "a hook or MCP command pointing at a missing or non-executable script",
            FullDescription: null,
            HelpUri: null,
            Why: "The harness runs a hook command and an MCP server command as a program: a script that is not tracked is not there after a clone, and a file whose index mode is `100644` cannot be executed on POSIX, so the command that was there to guard a tool never runs.",
            Do: "point the command at a script that is tracked and has the executable bit in the index (mode `100755`)",
            Not: "\"command\": \"./scripts/guard.sh\"   // the script is not tracked, or its index mode is 100644"),
        // R-063: the absolute machine paths in committed config.
        new RuleInfo(
            Id: "SYD0013",
            Title: "an absolute machine path in committed config",
            FullDescription: null,
            HelpUri: null,
            Why: "A hook or MCP command that names an absolute home path runs on the machine that wrote it: `/home/<user>/`, `/Users/<user>/` and `C:\\Users\\<user>\\` are not there on any other machine, sandbox or CI, so the command silently does not run.",
            Do: "use `$HOME/...` or `~/...` in the command, or stop tracking the file; `fix` rewrites a home path in a hook command to `$HOME/...`",
            Not: "// .claude/settings.json\n\"command\": \"/home/alice/.local/bin/cost-guard\"   // the path is on one machine only"),
        // R-070: the secrets in an AI item or config.
        new RuleInfo(
            Id: "SYD0014",
            Title: "a secret in an AI item or config",
            FullDescription: null,
            HelpUri: null,
            Why: "A tracked AI item or config file travels with every clone, and a session-loaded one puts the value into the context of every agent that works in the repository.",
            Do: "take the value out of the tracked file and read it from an environment variable or a secret store instead",
            Not: "// .claude/settings.json: a provider token under a secret-named key\n\"apiKey\": \"ghp_EXAMPLEONLY...\""),
        // R-072: the secret markers.
        new RuleInfo(
            Id: "SYD0015",
            Title: "an invalid, stale or over-cap secret marker",
            FullDescription: null,
            HelpUri: null,
            Why: "A marker exempts a secret from SYD0014: a marker with no valid kind or reason is an exemption nobody can review, a stale one silently exempts the next value put under it, and markers past the cap `secrets.markerCap` turn the exemption into the norm.",
            Do: "give the marker a kind of `test-fixture`, `public-key`, `example` or `placeholder` and a reason of at least ten characters, put it on the line of the value or on the line above it, remove the markers that exempt nothing, and keep the number of markers within `secrets.markerCap`",
            Not: "<!-- sy11a:allow-secret kind=example-value reason=\"a deliberate test value\" -->   // the kind is unknown\n<!-- sy11a:allow-secret kind=test-fixture reason=\"the acceptance fixture\" -->   // stale: no match under the marker"),
        // R-083: the drift between the two start sets.
        new RuleInfo(
            Id: "SYD0016",
            Title: "load-set drift, when the repository opts in",
            FullDescription: null,
            HelpUri: null,
            Why: "The two harnesses load different sets, and the research measured two load lists that drift over the fleet: Claude Code follows the `@` closure and the rules without `paths:`, opencode ignores both and loads what `opencode.json` names, so the instructions an agent reads in one harness are invisible in the other.",
            Do: "make the two start sets hold the same files, by naming the files one harness loads in the load list of the other",
            Not: "// the Claude Code start set holds AGENTS.md, .claude/rules/style.md and .claude/rules/testing.md\n// the opencode start set holds AGENTS.md only"),
        // R-080: the dead backticked paths.
        new RuleInfo(
            Id: "SYD0017",
            Title: "a dead backticked path, when the repository opts in",
            FullDescription: null,
            HelpUri: null,
            Why: "The agent reads a session-loaded file at every start and follows the paths in it: a backticked repository path that does not resolve sends the agent to a file that is not there, and the research measured dead references over the fleet.",
            Do: "point the span at the file that exists, or at its new path after a rename",
            Not: "`docs/okf/glossary.md`   // the file was renamed to docs/okf/terms.md"),
    ];

    // The rules the report names (R-002), through the one selection every
    // rule table shares (`RuleInfo.FiredIn`).
    public static IReadOnlyList<RuleInfo> For(IReadOnlyCollection<Finding> findings)
        => RuleInfo.FiredIn(All, findings);
}
