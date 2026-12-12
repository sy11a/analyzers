using Sy11a.Gate.Settings;

namespace Sy11a.Docs.Cli;

// The `docs` section of `sy11a-analyzers.json`: the keys a repository may
// move, their defaults and the ceilings the package fixes (case 0009 R-011,
// decision 0010).
//
// No key disables a rule. A value may lower a limit, raise it up to its
// ceiling, narrow a choice or add an entry to a list; nothing here turns a
// finding off, and the limits keep blocking by default.
//
// The keys of a group are leaves: the file writes them as nested objects
// ("fileLimits": { "agentsMd": { "lines": 150 } }), never as dotted names.
internal static class DocsSettings
{
    public static SettingsSection Section { get; } = new(
        "docs",
        [
            new IntSetting("sessionBudgetBytes.claude", "session budget (claude)", unit: "bytes", defaultValue: 32768, min: 1024, max: 65536),
            new IntSetting("sessionBudgetBytes.opencode", "session budget (opencode)", unit: "bytes", defaultValue: 32768, min: 1024, max: 65536),

            // The limits of the collections (R-041). The ceiling of a limit is
            // the top of its range; the line limit of a skill file has no
            // ceiling above its default, so it may only go down.
            new IntSetting("fileLimits.agentsMd.lines", "AGENTS.md limit (lines)", unit: "lines", defaultValue: 200, min: 1, max: 400),
            new IntSetting("fileLimits.agentsMd.bytes", "AGENTS.md limit (bytes)", unit: "bytes", defaultValue: 16384, min: 1, max: 32768),
            new IntSetting("fileLimits.unscopedRule.bytes", "unscoped rule limit (bytes)", unit: "bytes", defaultValue: 16384, min: 1, max: 32768),
            new IntSetting("fileLimits.skill.lines", "SKILL.md limit (lines)", unit: "lines", defaultValue: 500, min: 1, max: 500, reference: "spec R-041"),
            new IntSetting("fileLimits.skill.bytes", "SKILL.md limit (bytes)", unit: "bytes", defaultValue: 32768, min: 1, max: 65536),
            new IntSetting("fileLimits.agent.bytes", "agent body limit (bytes)", unit: "bytes", defaultValue: 16384, min: 1, max: 32768),
            new IntSetting("fileLimits.handoff.lines", "handoff limit (lines)", unit: "lines", defaultValue: 150, min: 1, max: 300),
            new IntSetting("fileLimits.handoff.bytes", "handoff limit (bytes)", unit: "bytes", defaultValue: 16384, min: 1, max: 32768),

            // The forms and the advisory checks: a choice narrows, it never
            // turns a finding off.
            new ChoiceSetting("claudeMdForm", "claude.md form", ["any", "symlink", "pointer"], "any"),
            new ChoiceSetting("loadSetParity", "load set parity", ["advisory", "block"], "advisory"),
            new ChoiceSetting("backtickPaths", "backtick paths", ["advisory", "block"], "advisory"),

            // The knowledge root: unset, the gate finds one itself (R-033);
            // set, it names a path of the repository that must exist.
            new PathSetting("knowledgeRoot", "knowledge root", mustExist: true),

            // The legacy homes a repository adds to the list of the package
            // (R-034): the list only grows.
            new StringListSetting("legacyHomes", "legacy homes", entriesArePaths: true),

            // The duplicate passages (R-085): the length of a shingle and the
            // files that stand for each other.
            new IntSetting("duplication.minWords", "duplication minimum words", unit: "words", defaultValue: 41, min: 30, max: 80),
            new PathPairListSetting("duplication.templatedSiblings", "templated siblings"),

            // The markers of a repository (R-073): the cap of the inventory.
            new IntSetting("secrets.markerCap", "marker cap", unit: "markers", defaultValue: 10, min: 0, max: 10),
        ]);
}
