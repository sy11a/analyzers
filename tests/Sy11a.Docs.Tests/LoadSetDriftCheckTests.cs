using System.Text.Json;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The drift between the two start sets, the advisory signal <c>load-set-drift</c> and SYD0016, through <c>check --full</c> on fixture
/// repositories (case 0009 R-083, R-003, R-011 and the clarification session 2026-10-26, slice 8): every file that only the Claude Code set
/// or only the opencode set holds, by its resolved path, with its bytes; the Claude Code files first, each side in ordinal order. With
/// <c>loadSetParity: block</c> each file is a SYD0016 finding and no signal. The assertions look at the drift alone.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class LoadSetDriftCheckTests
{
    private const string Kind = "load-set-drift";
    private const string Rule = "SYD0016";
    private const string Agents = "AGENTS.md=# Agents\n";
    private const string Block = """{"schemaVersion": 1, "docs": {"loadSetParity": "block"}}""";
    private const string BlockHeader = "- setting: load set parity advisory → block (sy11a-analyzers.json)";

    // The message of a file of the drift.
    private static string Message(string path, int bytes, bool claudeOnly)
    {
        string sides = claudeOnly ? "Claude Code start set and not in the opencode" : "opencode start set and not in the Claude Code";
        return path + " (" + FixtureText.Number(bytes) + " bytes) is in the " + sides + " start set";
    }

    // A drift signal of a file only the Claude Code set holds, as "kind path: message".
    private static string ClaudeOnly(string path, int bytes) => Kind + " " + path + ": " + Message(path, bytes, claudeOnly: true);

    // A drift signal of a file only the opencode set holds, as "kind path: message".
    private static string OpencodeOnly(string path, int bytes) => Kind + " " + path + ": " + Message(path, bytes, claudeOnly: false);

    // Fixture repositories (tracked files, index-only symbolic links) and their drift signals. A file whose content ends in "*N" holds that
    // text followed by N bytes of generated text.
    public static TheoryData<string[], string[], string[]> Fixtures { get; } = new()
    {
        // No drift: AGENTS.md alone, a CLAUDE.md link to it, a pointer CLAUDE.md next to it.
        { [Agents], [], [] },
        { [Agents], ["CLAUDE.md=AGENTS.md"], [] },
        { [Agents, "CLAUDE.md=@AGENTS.md\n"], [], [] },
        // A pointer CLAUDE.md with no AGENTS.md is the file opencode reads itself: it is in both sets.
        { ["CLAUDE.md=@AGENTS.md\n"], [], [] },
        // A pointer CLAUDE.md next to an AGENTS.md link: both sets hold the target of the link.
        { ["README.md=# Agents\n", "CLAUDE.md=@AGENTS.md\n"], ["AGENTS.md=README.md"], [] },
        // A CLAUDE.md with instructions of its own next to AGENTS.md is in the Claude Code set only, and the AGENTS.md it does not import
        // in the opencode set only.
        { [Agents, "CLAUDE.md=# Claude\n"], [], [ClaudeOnly("CLAUDE.md", 9), OpencodeOnly("AGENTS.md", 9)] },
        // A dangling AGENTS.md link counts as missing for opencode too (ruling 2026-10-27, #906): its entry is the regular CLAUDE.md, the
        // entry of Claude Code as well, so there is no drift.
        { ["CLAUDE.md=# Claude instructions\n"], ["AGENTS.md=missing.md"], [] },
        // The CONTEXT.md is an opencode entry only. With no AGENTS.md and no CLAUDE.md it is the entry of opencode, and Claude Code has none.
        { ["CONTEXT.md=# Context\n"], [], [OpencodeOnly("CONTEXT.md", 10)] },
        // A dangling AGENTS.md link next to a regular CONTEXT.md: opencode takes the CONTEXT.md.
        { ["CONTEXT.md=# Context\n"], ["AGENTS.md=missing.md"], [OpencodeOnly("CONTEXT.md", 10)] },
        // A dangling CLAUDE.md link next to a regular CONTEXT.md: opencode takes the CONTEXT.md, Claude Code keeps the dangling link.
        { ["CONTEXT.md=# Context\n"], ["CLAUDE.md=missing.md"], [OpencodeOnly("CONTEXT.md", 10)] },
        // A regular AGENTS.md wins over the CONTEXT.md: the CONTEXT.md is in neither set.
        { [Agents, "CONTEXT.md=# Context\n"], [], [] },
        // A regular CLAUDE.md wins over the CONTEXT.md: both harnesses read the CLAUDE.md, the CONTEXT.md is in neither set.
        { ["CLAUDE.md=# Claude\n", "CONTEXT.md=# Context\n"], [], [] },
        // Claude Code only: an unscoped rule, an @ import, the .claude/CLAUDE.md of the root.
        { [Agents, ".claude/rules/r.md=*100"], [], [ClaudeOnly(".claude/rules/r.md", 100)] },
        { ["AGENTS.md=@docs/k.md\n", "docs/k.md=*100"], [], [ClaudeOnly("docs/k.md", 100)] },
        { [Agents, ".claude/CLAUDE.md=*100"], [], [ClaudeOnly(".claude/CLAUDE.md", 100)] },
        // With no entry file and no opencode.json the opencode set is empty, and the drift is still computed.
        { [".claude/CLAUDE.md=*100"], [], [ClaudeOnly(".claude/CLAUDE.md", 100)] },
        // opencode only: an instructions file.
        { [Agents, "notes/a.md=*100", "opencode.json={\"instructions\": [\"notes/*.md\"]}"], [], [OpencodeOnly("notes/a.md", 100)] },
        // The order: the Claude Code files first (a/n.md sorts before docs/k.md, but it is an opencode file), each side in ordinal order.
        {
            ["AGENTS.md=@docs/k.md\n", "docs/k.md=*100", ".claude/rules/b.md=*20", ".claude/rules/a.md=*30", "a/n.md=*40", "notes/b.md=*50", "notes/a.md=*60", "opencode.json={\"instructions\": [\"notes/*.md\", \"a/*.md\"]}"],
            [],
            [ClaudeOnly(".claude/rules/a.md", 30), ClaudeOnly(".claude/rules/b.md", 20), ClaudeOnly("docs/k.md", 100), OpencodeOnly("a/n.md", 40), OpencodeOnly("notes/a.md", 60), OpencodeOnly("notes/b.md", 50)]
        },
        // A rule that links to AGENTS.md is the AGENTS.md both sets hold; a rule that links elsewhere is drift on the path of its target.
        { [Agents], [".claude/rules/agents.md=../../AGENTS.md"], [] },
        { [Agents, "docs/x.md=*100"], [".claude/rules/x.md=../../docs/x.md"], [ClaudeOnly("docs/x.md", 100)] },
        // A rule link and an instructions entry that name one file are one file in both sets.
        { [Agents, "docs/x.md=*100", "opencode.json={\"instructions\": [\"docs/x.md\"]}"], [".claude/rules/x.md=../../docs/x.md"], [] },
        // A CLAUDE.md among the rules is an unscoped rule; one among the agents, or in a .claude directory below the root, is in no set.
        { [".claude/rules/CLAUDE.md=# Claude\n"], [], [ClaudeOnly(".claude/rules/CLAUDE.md", 9)] },
        { [Agents, ".claude/rules/CLAUDE.md=# Claude\n", ".claude/agents/CLAUDE.md=# Claude\n", "a/.claude/CLAUDE.md=# Claude\n"], [], [ClaudeOnly(".claude/rules/CLAUDE.md", 9)] },
        // A scoped rule is in no start set.
        { [Agents, ".claude/rules/s.md=---\npaths:\n  - src/**\n---\n# s\n"], [], [] },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task TheDriftIsEveryFileOnlyOneStartSetHoldsAsync(IEnumerable<string> files, IEnumerable<string> links, IEnumerable<string> signals)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(RepositoryChecks.Expanded(files), links);

        Assert.Equal(signals, outcome.Signals(Kind), StringComparer.Ordinal);
        outcome.AssertRuleMessages(Rule, []);
    }

    // By default the drift is an advisory signal: listed in the SARIF (no line) and in the advisory section, the exit code left at zero.
    [Fact]
    public async Task TheDriftIsAnAdvisorySignalByDefaultAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents, ".claude/rules/r.md=" + FixtureText.Of(100)], ["CLAUDE.md=AGENTS.md"]);

        outcome.AssertMessages([]);
        string message = Message(".claude/rules/r.md", 100, claudeOnly: true);
        Assert.Contains("## Advisory (not gated)", outcome.Run.Output, StringComparison.Ordinal);
        Assert.Contains("- load-set-drift `.claude/rules/r.md`: " + message, outcome.Run.Output, StringComparison.Ordinal);
        JsonElement signal = Assert.Single(outcome.Advisory().EnumerateArray());
        Assert.Equal((Kind, ".claude/rules/r.md", message), (signal.GetProperty("kind").GetString(), signal.GetProperty("path").GetString(), signal.GetProperty("message").GetString()));
        Assert.False(signal.TryGetProperty("line", out _));
    }

    // With `loadSetParity: block` every file of the drift is a SYD0016 finding on line 1, in the order of the drift, and no signal; the
    // header names the setting.
    [Fact]
    public async Task ABlockedDriftIsOneFindingPerFileAndNoSignalAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Agents, ".claude/rules/r.md=" + FixtureText.Of(100), "notes/a.md=" + FixtureText.Of(60), "opencode.json={\"instructions\": [\"notes/*.md\"]}"],
            ["CLAUDE.md=AGENTS.md"],
            Block);

        outcome.AssertMessages(
        [
            Rule + " .claude/rules/r.md:1: " + Message(".claude/rules/r.md", 100, claudeOnly: true),
            Rule + " notes/a.md:1: " + Message("notes/a.md", 60, claudeOnly: false),
        ]);
        Assert.Empty(outcome.Signals(Kind));
        Assert.Contains("## `SYD0016`", outcome.Run.Output, StringComparison.Ordinal);
        Assert.Contains(BlockHeader, outcome.Run.Output, StringComparison.Ordinal);
    }

    // With `loadSetParity: block` and no drift the run is clean, and the header still names the setting.
    [Fact]
    public async Task ABlockedRepositoryWithoutDriftIsCleanAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents], ["CLAUDE.md=AGENTS.md"], Block);

        outcome.AssertMessages([]);
        Assert.StartsWith("sy11a-docs: clean", outcome.Run.Output, StringComparison.Ordinal);
        Assert.Contains(BlockHeader, outcome.Run.Output, StringComparison.Ordinal);
    }
}
