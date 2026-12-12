using System.Text;

namespace Sy11a.Docs.Tests;

/// <summary>
/// SYD0003, the session start sets, through <c>check --full</c> on fixture repositories (case 0009 R-040, R-011 and S-3, and the
/// clarification 2026-10-26 for <c>MEMORY.md</c>): the Claude Code set (entry file, <c>@</c> closure, unscoped rules; a tracked <c>MEMORY.md</c> is no part of it) and the opencode set
/// (<c>AGENTS.md</c> and the <c>instructions</c> files), each within its budget. The Claude Code set counts one real file once, under the
/// first name it is loaded by (ruling of the maintainer 2026-10-27, #947), and the opencode set counts one real file once per name. The
/// files stay within their own collection limits where the case allows it, so only the start set is judged; the assertions look at SYD0003
/// alone.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class StartSetCheckTests
{
    private const string Rule = "SYD0003";
    private const int DefaultBudget = 32768;

    // A lone AGENTS.md of 45 bytes that imports the three knowledge files.
    private const string ImportingAgents = "AGENTS.md=# Agents\n@docs/k1.md\n@docs/k2.md\n@docs/k3.md\n";
    private const int ImportingAgentsBytes = 45;
    private const int KnowledgeBytes = 14000;

    // A lone AGENTS.md of 9 bytes.
    private const string Agents = "AGENTS.md=# Agents\n";
    private const int AgentsBytes = 9;

    private const string OpencodeNotes = "opencode.json={\"instructions\": [\"notes/*.md\"]}";

    internal static string Text(int bytes) => FixtureText.Of(bytes);

    // The Claude Code set of S-3: the importing AGENTS.md and its three knowledge files, of the total bytes together.
    private static string[] KnowledgeSet(int total)
        => [ImportingAgents, "docs/k1.md=" + Text(KnowledgeBytes), "docs/k2.md=" + Text(KnowledgeBytes), "docs/k3.md=" + Text(total - ImportingAgentsBytes - (2 * KnowledgeBytes))];

    // The opencode set of 33,022 bytes: AGENTS.md (22 bytes, importing docs/big.md, which opencode does not read) and three notes.
    private static string[] NotesSet()
        => ["AGENTS.md=# Agents\n@docs/big.md\n", "docs/big.md=" + Text(10000), "notes/a.md=" + Text(16000), "notes/b.md=" + Text(15000), "notes/c.md=" + Text(2000), OpencodeNotes];

    private static string Number(int value) => FixtureText.Number(value);

    // The start of the message of SYD0003, as R-040 asks for it: the bytes and the token estimate (0.38 per byte, rounded).
    private static string Head(string harness, int total)
    {
        int tokens = (int)Math.Round(total * 0.38, MidpointRounding.AwayFromZero);
        return "the " + harness + " start set is " + Number(total) + " bytes (about " + Number(tokens) + " tokens)";
    }

    // The message of SYD0003: the head, the budget and the largest files.
    private static string Expected(string harness, int total, params string[] largest)
        => Head(harness, total) + ", over the budget of " + Number(DefaultBudget) + " bytes; largest: " + string.Join(", ", largest);

    private static string Sized(string path, int bytes) => path + " (" + Number(bytes) + ")";

    // The one SYD0003 finding of a run, on the path, as "rule path:line: message".
    private static string Finding(string path, string message) => Rule + " " + path + ":1: " + message;

    [Fact]
    public async Task S3_A41KibClaudeSetFailsTheDefaultIsCleanWithARaisedBudgetAndExitsTwoPastTheCeilingAsync()
    {
        const int total = 41 * 1024;
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(KnowledgeSet(total));

        using (CheckedRepository defaultBudget = await RepositoryChecks.CheckAsync(fixture))
        {
            string message = Expected(
                "Claude Code",
                total,
                Sized("docs/k1.md", KnowledgeBytes),
                Sized("docs/k2.md", KnowledgeBytes),
                Sized("docs/k3.md", total - ImportingAgentsBytes - (2 * KnowledgeBytes)));
            defaultBudget.AssertRuleMessages(Rule, [Finding("AGENTS.md", message)]);
            Assert.Contains("## `SYD0003`", defaultBudget.Run.Output, StringComparison.Ordinal);
        }

        await fixture.TrackAsync("sy11a-analyzers.json", """{"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"claude": 49152}}}""");
        using (CheckedRepository raised = await RepositoryChecks.CheckAsync(fixture))
        {
            raised.AssertMessages([]);
            string[] lines = [.. raised.Run.Output.Split('\n').Select(line => line.TrimEnd('\r'))];
            Assert.Equal("sy11a-docs: clean", lines[0]);
            Assert.Equal("- setting: session budget (claude) 32768 → 49152 bytes (sy11a-analyzers.json)", lines[1]);
        }

        await fixture.TrackAsync("sy11a-analyzers.json", """{"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"claude": 70000}}}""");
        DocsRun pastCeiling = await DocsRun.RunAsync("check", "--full", fixture.Root);
        pastCeiling.AssertFailed("SY-SETTINGS", "docs.sessionBudgetBytes.claude");
        pastCeiling.AssertErrorSarif("SY-SETTINGS");
    }

    // A rule over the budget with the rest of the set, behind a frontmatter: a `paths:` key scopes it out of the start set, nothing else does.
    [Theory]
    [InlineData("---\npaths:\n  - \"src/**\"\n---\n", 0)]
    [InlineData("---\r\npaths: [src/**]\r\n---\r\n", 0)]
    [InlineData("\uFEFF---\npaths:\n  - docs/**\n---\n", 0)]
    [InlineData("", 1)]
    [InlineData("---\ndescription: a rule\n---\n", 1)]
    [InlineData("---\nmeta:\n  paths: x\n---\n", 1)]
    [InlineData("---\npaths: x\n", 1)]
    [InlineData("# paths: x\n", 1)]
    public async Task ARuleWithAPathsFrontmatterIsNotPartOfTheStartSetAsync(string frontmatter, int findings)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Agents, ".claude/rules/scoped.md=" + frontmatter + Text(16000), ".claude/rules/other.md=" + Text(16000), ".claude/rules/small.md=" + Text(1000)]);

        Assert.Equal(findings, outcome.Results().Count(result => result.StartsWith(Rule + " ", StringComparison.Ordinal)));
    }

    // A tracked MEMORY.md is no part of the Claude Code start set (R-040, clarification 2026-10-26): the harness reads its memory from
    // the machine, never from the repository. Old rule: the file counted at its first 200 lines (20,000 bytes of 100-byte lines) at most, so the
    // 30,009-byte set below with a 40,000-byte MEMORY.md was 50,009 bytes (finding); now it stays 30,009 bytes and clean, root or subdirectory.
    [Theory]
    [InlineData("MEMORY.md", 5000)]
    [InlineData("MEMORY.md", 40000)]
    [InlineData("docs/MEMORY.md", 40000)]
    public async Task ATrackedMemoryFileIsNoPartOfTheStartSetAsync(string path, int bytes)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Agents, ".claude/rules/r1.md=" + Text(15000), ".claude/rules/r2.md=" + Text(15000), path + "=" + Text(bytes)]);

        Assert.DoesNotContain(outcome.Results(), result => result.StartsWith(Rule + " ", StringComparison.Ordinal));
    }

    // A set that is over the budget on its own names no MEMORY.md among its largest files, root or subdirectory, and its size leaves the
    // two 40,000-byte memory files out (old rule: 33,009 + 20,000 + 20,000 bytes, with both MEMORY.md among the largest).
    [Fact]
    public async Task AnOverBudgetSetNeitherCountsNorNamesATrackedMemoryFileAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Agents, ".claude/rules/r1.md=" + Text(17000), ".claude/rules/r2.md=" + Text(16000), "MEMORY.md=" + Text(40000), "docs/MEMORY.md=" + Text(40000)]);

        outcome.AssertRuleMessages(
            Rule,
            [Finding("AGENTS.md", Expected("Claude Code", AgentsBytes + 33000, Sized(".claude/rules/r1.md", 17000), Sized(".claude/rules/r2.md", 16000), Sized("AGENTS.md", AgentsBytes)))]);
    }

    // The start set is measured in the bytes of the files (R-040), not in the bytes of the decoded text. The file is AGENTS.md alone, the
    // budget 32,768. Old measure (UTF-8 bytes of the decoded text): the BOM is dropped (3 fewer) and each invalid byte becomes U+FFFD (3 bytes).
    //   BOM:     32,766 ASCII + 3 BOM bytes = 32,769 bytes (over by 1); old 32,766 (clean, no finding).
    //   Invalid: 32,765 ASCII + 4 x 0xFF    = 32,769 bytes (over by 1); old 32,765 + 12 = 32,777.
    //   Both:    32,762 ASCII + BOM + 4 x 0xFF = 32,769 bytes; old 32,762 + 12 = 32,774.
    //   A file deleted from the working tree is counted by the bytes of its blob.
    [Theory]
    [InlineData(32766, true, 0, 32769, false)]
    [InlineData(32765, false, 4, 32769, false)]
    [InlineData(32762, true, 4, 32769, false)]
    [InlineData(32766, true, 0, 32769, true)]
    public async Task AStartSetFileIsCountedByItsBytesBomAndInvalidUtf8IncludedAsync(int ascii, bool bom, int invalid, int total, bool deleted)
    {
        List<byte> bytes = [];
        if (bom)
        {
            bytes.AddRange([0xEF, 0xBB, 0xBF]);
        }

        bytes.AddRange(Encoding.ASCII.GetBytes(Text(ascii)));
        bytes.AddRange(Enumerable.Repeat((byte)0xFF, invalid));
        Assert.Equal(total, bytes.Count);
        using GitFixture fixture = await GitFixture.CreateAsync();
        await File.WriteAllBytesAsync(Path.Combine(fixture.Root, "AGENTS.md"), [.. bytes], TestContext.Current.CancellationToken);
        _ = await fixture.GitAsync("add", "--", "AGENTS.md");
        if (deleted)
        {
            File.Delete(Path.Combine(fixture.Root, "AGENTS.md"));
        }

        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(fixture);

        Assert.Contains(
            outcome.Messages(),
            result => result.StartsWith(Finding("AGENTS.md", Head("Claude Code", total)), StringComparison.Ordinal));
    }

    // Each harness has its own budget: raising the opencode one clears the opencode set, and raising the Claude one leaves the opencode
    // set at its default budget.
    [Theory]
    [InlineData("""{"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"opencode": 40000}}}""", "- setting: session budget (opencode) 32768 → 40000 bytes (sy11a-analyzers.json)", null)]
    [InlineData(
        """{"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"claude": 49152}}}""",
        "- setting: session budget (claude) 32768 → 49152 bytes (sy11a-analyzers.json)",
        "SYD0003 AGENTS.md:1: the opencode start set is 33022 bytes (about 12548 tokens), over the budget of 32768 bytes; largest: notes/a.md (16000), notes/b.md (15000), notes/c.md (2000)")]
    public async Task EachHarnessHasItsOwnBudgetSettingAsync(string settings, string header, string? finding)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(NotesSet(), settings: settings);

        outcome.AssertRuleMessages(Rule, finding is null ? [] : [finding]);
        Assert.Contains(header, outcome.Run.Output, StringComparison.Ordinal);
    }

    // Fixture repositories (tracked files, index-only symbolic links) and their SYD0003 findings, as "rule path:line: message". A file
    // whose content ends in "*N" holds that text followed by N bytes of generated text.
    public static TheoryData<string[], string[], string[]> Fixtures { get; } = new()
    {
        // The budget itself is within it, one byte more is not.
        { ["AGENTS.md=# Agents\n@docs/k1.md\n@docs/k2.md\n@docs/k3.md\n", "docs/k1.md=*14000", "docs/k2.md=*14000", "docs/k3.md=*4723"], [], [] },
        {
            ["AGENTS.md=# Agents\n@docs/k1.md\n@docs/k2.md\n@docs/k3.md\n", "docs/k1.md=*14000", "docs/k2.md=*14000", "docs/k3.md=*4724"],
            [],
            ["SYD0003 AGENTS.md:1: the Claude Code start set is 32769 bytes (about 12452 tokens), over the budget of 32768 bytes; largest: docs/k1.md (14000), docs/k2.md (14000), docs/k3.md (4724)"]
        },
        // The three largest files, a tie broken by the path; the rules at any depth count.
        {
            ["AGENTS.md=# Agents\n", ".claude/rules/a.md=*12000", ".claude/rules/c.md=*10000", ".claude/rules/b.md=*10000", ".claude/rules/sub/d.md=*1000"],
            [],
            ["SYD0003 AGENTS.md:1: the Claude Code start set is 33009 bytes (about 12543 tokens), over the budget of 32768 bytes; largest: .claude/rules/a.md (12000), .claude/rules/b.md (10000), .claude/rules/c.md (10000)"]
        },
        // The opencode set is AGENTS.md and the instructions files: no import (docs/big.md) and no rule.
        {
            ["AGENTS.md=# Agents\n@docs/big.md\n", "docs/big.md=*10000", "notes/a.md=*16000", "notes/b.md=*15000", "notes/c.md=*2000", "opencode.json={\"instructions\": [\"notes/*.md\"]}"],
            [],
            ["SYD0003 AGENTS.md:1: the opencode start set is 33022 bytes (about 12548 tokens), over the budget of 32768 bytes; largest: notes/a.md (16000), notes/b.md (15000), notes/c.md (2000)"]
        },
        // A CLAUDE.md symlink to AGENTS.md counts AGENTS.md once, under the path of the target; the finding is on the entry file, CLAUDE.md,
        // and the tie of the two 16,000-byte files is broken by the ordinal path ('.' before 'A').
        {
            ["AGENTS.md=*16000", ".claude/rules/r1.md=*16000", ".claude/rules/r2.md=*1000"],
            ["CLAUDE.md=AGENTS.md"],
            ["SYD0003 CLAUDE.md:1: the Claude Code start set is 33000 bytes (about 12540 tokens), over the budget of 32768 bytes; largest: .claude/rules/r1.md (16000), AGENTS.md (16000), .claude/rules/r2.md (1000)"]
        },
        // Counted once, the set is 24,000 bytes and clean; twice, it would be 40,000 bytes.
        { ["AGENTS.md=*16000", ".claude/rules/r.md=*8000"], ["CLAUDE.md=AGENTS.md"], [] },
        // The root CLAUDE.md and the .claude/CLAUDE.md import the same file: the shared file (about 20,000 bytes) counts once; counted twice
        // the set would pass 40,000 bytes and SYD0003 would fire.
        { ["CLAUDE.md=@docs/k.md\n", ".claude/CLAUDE.md=@../docs/k.md\n", "docs/k.md=*20000"], [], [] },
        // The .claude/CLAUDE.md of the root and its closure are in the Claude Code set: without them the set is 17,009 bytes.
        {
            ["AGENTS.md=# Agents\n", ".claude/CLAUDE.md=@../docs/k.md\n", "docs/k.md=*16000", ".claude/rules/r1.md=*16000", ".claude/rules/r2.md=*1000"],
            [],
            ["SYD0003 AGENTS.md:1: the Claude Code start set is 33023 bytes (about 12549 tokens), over the budget of 32768 bytes; largest: .claude/rules/r1.md (16000), docs/k.md (16000), .claude/rules/r2.md (1000)"]
        },
        // A file both closures reach is counted once: twice, the set would be 49,026 bytes.
        {
            ["AGENTS.md=@docs/k.md\n", ".claude/CLAUDE.md=@../docs/k.md\n", "docs/k.md=*16000", ".claude/rules/r1.md=*16000", ".claude/rules/r2.md=*1001"],
            [],
            ["SYD0003 AGENTS.md:1: the Claude Code start set is 33026 bytes (about 12550 tokens), over the budget of 32768 bytes; largest: .claude/rules/r1.md (16000), docs/k.md (16000), .claude/rules/r2.md (1001)"]
        },
        // A symlinked rule is judged by its target: a `paths:` frontmatter there scopes it out of the set, and without one the target counts.
        {
            ["AGENTS.md=# Agents\n", "docs/scoped.md=---\npaths:\n  - src/**\n---\n*16000", ".claude/rules/other.md=*16000", ".claude/rules/small.md=*1000"],
            [".claude/rules/scoped.md=../../docs/scoped.md"],
            []
        },
        {
            ["AGENTS.md=# Agents\n", "docs/scoped.md=*16000", ".claude/rules/other.md=*16000", ".claude/rules/small.md=*1000"],
            [".claude/rules/scoped.md=../../docs/scoped.md"],
            ["SYD0003 AGENTS.md:1: the Claude Code start set is 33009 bytes (about 12543 tokens), over the budget of 32768 bytes; largest: .claude/rules/other.md (16000), docs/scoped.md (16000), .claude/rules/small.md (1000)"]
        },
        // An estimate at exactly .5 tokens (32,775 * 0.38 = 12,454.5) rounds away from zero.
        {
            ["AGENTS.md=# Agents\n", ".claude/rules/a.md=*16000", ".claude/rules/b.md=*16766"],
            [],
            ["SYD0003 AGENTS.md:1: the Claude Code start set is 32775 bytes (about 12455 tokens), over the budget of 32768 bytes; largest: .claude/rules/b.md (16766), .claude/rules/a.md (16000), AGENTS.md (9)"]
        },
        // With no entry file at the root, the Claude Code finding is on the tracked .claude/CLAUDE.md of the root (here a link, counted by
        // its target), not on the first file of the set in ordinal order (.claude/rules/B.md).
        {
            ["notes/p.md=*16000", ".claude/rules/B.md=*16000", ".claude/rules/a.md=*1000"],
            [".claude/CLAUDE.md=../notes/p.md"],
            ["SYD0003 .claude/CLAUDE.md:1: the Claude Code start set is 33000 bytes (about 12540 tokens), over the budget of 32768 bytes; largest: .claude/rules/B.md (16000), notes/p.md (16000), .claude/rules/a.md (1000)"]
        },
        // The same with a regular .claude/CLAUDE.md: the finding is on it.
        {
            [".claude/CLAUDE.md=*16000", ".claude/rules/B.md=*16000", ".claude/rules/a.md=*1000"],
            [],
            ["SYD0003 .claude/CLAUDE.md:1: the Claude Code start set is 33000 bytes (about 12540 tokens), over the budget of 32768 bytes; largest: .claude/CLAUDE.md (16000), .claude/rules/B.md (16000), .claude/rules/a.md (1000)"]
        },
        // A dangling .claude/CLAUDE.md link adds nothing to the set, and the finding is still on it.
        {
            [".claude/rules/B.md=*16000", ".claude/rules/a.md=*17000"],
            [".claude/CLAUDE.md=missing.md"],
            ["SYD0003 .claude/CLAUDE.md:1: the Claude Code start set is 33000 bytes (about 12540 tokens), over the budget of 32768 bytes; largest: .claude/rules/a.md (17000), .claude/rules/B.md (16000)"]
        },
        // With no entry file at the root and no .claude/CLAUDE.md, the finding is on the first file of the set in ordinal order ('B' before
        // 'a'), not on the largest one.
        {
            [".claude/rules/B.md=*16000", ".claude/rules/a.md=*17000"],
            [],
            ["SYD0003 .claude/rules/B.md:1: the Claude Code start set is 33000 bytes (about 12540 tokens), over the budget of 32768 bytes; largest: .claude/rules/a.md (17000), .claude/rules/B.md (16000)"]
        },
        // A MEMORY.md that an entry file imports counts as that file, in full: 30,000 bytes (300 lines), a set of 33,011 bytes and a finding that
        // names it. The old and the new code agree on this row; it pins that a loaded MEMORY.md counts in full.
        {
            ["AGENTS.md=@MEMORY.md\n", "MEMORY.md=*30000", ".claude/rules/r.md=*3000"],
            [],
            ["SYD0003 AGENTS.md:1: the Claude Code start set is 33011 bytes (about 12544 tokens), over the budget of 32768 bytes; largest: MEMORY.md (30000), .claude/rules/r.md (3000), AGENTS.md (11)"]
        },
        {
            ["CLAUDE.md=@MEMORY.md\n", "MEMORY.md=*30000", ".claude/rules/r.md=*3000"],
            [],
            ["SYD0003 CLAUDE.md:1: the Claude Code start set is 33011 bytes (about 12544 tokens), over the budget of 32768 bytes; largest: MEMORY.md (30000), .claude/rules/r.md (3000), CLAUDE.md (11)"]
        },
        // The same for a MEMORY.md that a rule symlinks to: the rule loads it in full (33,009 bytes; old and new code agree).
        {
            ["AGENTS.md=# Agents\n", "MEMORY.md=*30000", ".claude/rules/r.md=*3000"],
            [".claude/rules/m.md=../../MEMORY.md"],
            ["SYD0003 AGENTS.md:1: the Claude Code start set is 33009 bytes (about 12543 tokens), over the budget of 32768 bytes; largest: MEMORY.md (30000), .claude/rules/r.md (3000), AGENTS.md (9)"]
        },
        // A regular (no link) .claude/rules/MEMORY.md without `paths:` is an unscoped rule and counts in full.
        {
            ["AGENTS.md=# Agents\n", ".claude/rules/MEMORY.md=*30000", ".claude/rules/r.md=*3000"],
            [],
            ["SYD0003 AGENTS.md:1: the Claude Code start set is 33009 bytes (about 12543 tokens), over the budget of 32768 bytes; largest: .claude/rules/MEMORY.md (30000), .claude/rules/r.md (3000), AGENTS.md (9)"]
        },
        // With no entry file at the root, the opencode finding is on opencode.json.
        {
            ["notes/a.md=*16000", "notes/b.md=*15000", "notes/c.md=*2000", "opencode.json={\"instructions\": [\"notes/*.md\"]}"],
            [],
            ["SYD0003 opencode.json:1: the opencode start set is 33000 bytes (about 12540 tokens), over the budget of 32768 bytes; largest: notes/a.md (16000), notes/b.md (15000), notes/c.md (2000)"]
        },
        // With no AGENTS.md, the opencode entry is CLAUDE.md: it counts, and the finding is on it.
        {
            ["CLAUDE.md=*16000", "notes/a.md=*16000", "notes/b.md=*1000", "opencode.json={\"instructions\": [\"notes/*.md\"]}"],
            [],
            ["SYD0003 CLAUDE.md:1: the opencode start set is 33000 bytes (about 12540 tokens), over the budget of 32768 bytes; largest: CLAUDE.md (16000), notes/a.md (16000), notes/b.md (1000)"]
        },
        // Dangling AGENTS.md and CLAUDE.md links count as missing for opencode and there is no CONTEXT.md (ruling 2026-10-27, #906): the
        // finding is on opencode.json.
        {
            ["notes/a.md=*16000", "notes/b.md=*15000", "notes/c.md=*2000", "opencode.json={\"instructions\": [\"notes/*.md\"]}"],
            ["AGENTS.md=missing.md", "CLAUDE.md=missing.md"],
            ["SYD0003 opencode.json:1: the opencode start set is 33000 bytes (about 12540 tokens), over the budget of 32768 bytes; largest: notes/a.md (16000), notes/b.md (15000), notes/c.md (2000)"]
        },
        // With no AGENTS.md and no CLAUDE.md, the opencode entry is CONTEXT.md: it counts, and the finding is on it.
        {
            ["CONTEXT.md=*16000", "notes/a.md=*16000", "notes/b.md=*1000", "opencode.json={\"instructions\": [\"notes/*.md\"]}"],
            [],
            ["SYD0003 CONTEXT.md:1: the opencode start set is 33000 bytes (about 12540 tokens), over the budget of 32768 bytes; largest: CONTEXT.md (16000), notes/a.md (16000), notes/b.md (1000)"]
        },
        // A CONTEXT.md alone at the root is the entry of opencode, and the set it holds is over the budget: the finding names it
        // (ruling of the maintainer 2026-10-27, #906).
        {
            ["CONTEXT.md=*33000"],
            [],
            ["SYD0003 CONTEXT.md:1: the opencode start set is 33000 bytes (about 12540 tokens), over the budget of 32768 bytes; largest: CONTEXT.md (33000)"]
        },
        // The opencode set does not hold the .claude/CLAUDE.md of the root (ruling 2026-10-24): it is 32,768 bytes, at its budget.
        { ["AGENTS.md=# Agents\n", ".claude/CLAUDE.md=*16000", "notes/a.md=*16000", "notes/b.md=*16759", "opencode.json={\"instructions\": [\"notes/*.md\"]}"], [], [] },
        // An instructions entry outside the repository adds nothing to the opencode set: it is 32,768 bytes, at its budget (#745).
        { ["AGENTS.md=# Agents\n", "notes/a.md=*16000", "notes/b.md=*16759", "opencode.json={\"instructions\": [\"notes/*.md\", \"/notes/a.md\", \"~/notes/b.md\", \"C:/notes/a.md\"]}"], [], [] },
        // A pointer CLAUDE.md is the Claude Code entry: it counts with the AGENTS.md it imports, and the finding is on it.
        {
            ["CLAUDE.md=@AGENTS.md\n", "AGENTS.md=*16000", ".claude/rules/r1.md=*16000", ".claude/rules/r2.md=*1000"],
            [],
            ["SYD0003 CLAUDE.md:1: the Claude Code start set is 33011 bytes (about 12544 tokens), over the budget of 32768 bytes; largest: .claude/rules/r1.md (16000), AGENTS.md (16000), .claude/rules/r2.md (1000)"]
        },
        // A file below a directory link that is both an import and a rule under one linked name counts once (#900): 20,000 bytes and a
        // 28-byte entry file; counted twice, the set would be 40,028 bytes.
        { ["CLAUDE.md=@.claude/rules/a.md\n", "shared/rules/a.md=*20000"], [".claude/rules=../shared/rules"], [] },
        {
            ["CLAUDE.md=@.claude/rules/a.md\n", "shared/rules/a.md=*20000"],
            [".claude=shared/claude", "shared/claude/rules=../../shared/rules"],
            []
        },
        // One real file that the harness loads under two linked names counts once, under the first name of its load order: the import comes
        // before the rule (ruling of the maintainer 2026-10-27, #947). The set is 16,510 bytes and clean; counted once per name, it would
        // be 33,010 bytes.
        { ["CLAUDE.md=@alt/a.md\n", "shared/rules/a.md=*16500"], [".claude/rules=../shared/rules", "alt=shared/rules"], [] },
        // The same real file as an import and as a rule, over the budget: the report names the name it is loaded by first, the name of the
        // import, and not the real path of the rule.
        {
            ["CLAUDE.md=@alt/a.md\n", "shared/rules/a.md=*33000"],
            [".claude/rules=../shared/rules", "alt=shared/rules"],
            ["SYD0003 CLAUDE.md:1: the Claude Code start set is 33010 bytes (about 12544 tokens), over the budget of 32768 bytes; largest: alt/a.md (33000), CLAUDE.md (10)"]
        },
        // R-040: every `.claude/rules/**/*.md` without a `paths:` frontmatter is in the Claude Code set, whatever its name.
        {
            ["AGENTS.md=# Agents\n", ".claude/rules/CLAUDE.md=*16000", ".claude/rules/x.md=*16000", ".claude/rules/y.md=*1000"],
            [],
            ["SYD0003 AGENTS.md:1: the Claude Code start set is 33009 bytes (about 12543 tokens), over the budget of 32768 bytes; largest: .claude/rules/CLAUDE.md (16000), .claude/rules/x.md (16000), .claude/rules/y.md (1000)"]
        },
        // The opencode set is no part of the ruling of #947: it counts one real file once per name, as opencode v1.19.4 loads it, and the
        // name it holds a file by is the name its `instructions` entry spells, not the name of a link. The file below the link is one file
        // of the set: 33,009 bytes and a finding that names it.
        {
            ["AGENTS.md=# Agents\n", "shared/notes.md=*33000", "opencode.json={\"instructions\": [\"shared/notes.md\"]}"],
            ["alt=shared"],
            ["SYD0003 AGENTS.md:1: the opencode start set is 33009 bytes (about 12543 tokens), over the budget of 32768 bytes; largest: shared/notes.md (33000), AGENTS.md (9)"]
        },
        // One real file that the opencode set reaches under two names counts once per name (opencode dedupes by lexical path, #947):
        // 33,009 bytes and a finding that names both names; counted once, the set would be 16,509 bytes.
        {
            ["AGENTS.md=# Agents\n", "shared/notes.md=*16500", "opencode.json={\"instructions\": [\"a/notes.md\", \"b/notes.md\"]}"],
            ["a=shared", "b=shared"],
            ["SYD0003 AGENTS.md:1: the opencode start set is 33009 bytes (about 12543 tokens), over the budget of 32768 bytes; largest: a/notes.md (16500), b/notes.md (16500), AGENTS.md (9)"]
        },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task EachStartSetIsWithinItsBudgetAsync(IEnumerable<string> files, IEnumerable<string> links, IEnumerable<string> findings)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(RepositoryChecks.Expanded(files), links);

        outcome.AssertRuleMessages(Rule, findings);
    }
}
