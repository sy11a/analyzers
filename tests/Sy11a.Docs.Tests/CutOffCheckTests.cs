namespace Sy11a.Docs.Tests;

/// <summary>
/// SYD0004, the hard cut-offs of the harnesses, through <c>check --full</c> on fixture repositories (case 0009 R-042 and the clarification
/// session 2026-10-26, slice 8): the Codex <c>AGENTS.md</c> chain at 32,768 bytes, on the level the cut falls in, and an on-demand file (a
/// <c>paths:</c> rule, the entry file of a level below the root, a <c>.claude/CLAUDE.md</c> below the root) at 40,000 characters. Other
/// rules may fire on the large fixtures (the start set, the entry-file form); the assertions look at SYD0004 alone.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class CutOffCheckTests
{
    private const string Rule = "SYD0004";
    private const string Agents = "AGENTS.md=# Agents\n";

    // A frontmatter that scopes a rule to its paths: 26 characters.
    private const string ScopedFrontmatter = "---\npaths:\n  - src/**\n---\n";

    // The SYD0004 finding of a Codex chain on the path, as "rule path:line: message", with the files of the chain as "path (bytes)".
    private static string Chain(string path, int total, params string[] files)
    {
        return Rule + " " + path + ":1: the Codex AGENTS.md chain from the root to " + path + " is " + FixtureText.Number(total)
            + " bytes, past the cut-off of 32768 bytes (Codex project_doc_max_bytes); chain: " + string.Join(", ", files);
    }

    // The SYD0004 finding of an on-demand file, as "rule path:line: message".
    private static string OnDemand(string path, int characters)
    {
        return Rule + " " + path + ":1: " + path + " is " + FixtureText.Number(characters)
            + " characters, past the 40000-character cut-off of an on-demand file (Claude Code 2.1.309); the harness reads no character past it";
    }

    // Fixture repositories (tracked files, index-only symbolic links) and their SYD0004 findings for the Codex chain. A file whose content
    // ends in "*N" holds that text followed by N bytes of generated text.
    public static TheoryData<string[], string[], string[]> ChainFixtures { get; } = new()
    {
        // The chain at the cut-off is within it; one byte more and the cut falls in sub/AGENTS.md.
        { ["AGENTS.md=*16000", "sub/AGENTS.md=*16768"], [], [] },
        { ["AGENTS.md=*16000", "sub/AGENTS.md=*16769"], [], [Chain("sub/AGENTS.md", 32769, "AGENTS.md (16000)", "sub/AGENTS.md (16769)")] },
        // A deeper level is past the cut too, and it gets no finding of its own; a sibling branch has a chain of its own (16,100 bytes).
        {
            ["AGENTS.md=*16000", "sub/AGENTS.md=*16769", "sub/deep/AGENTS.md=*10", "other/AGENTS.md=*100"],
            [],
            [Chain("sub/AGENTS.md", 32769, "AGENTS.md (16000)", "sub/AGENTS.md (16769)")]
        },
        // A CLAUDE.md is no part of the chain: with it the chain of sub/deep would be 52,768 bytes.
        { ["AGENTS.md=*16000", "sub/CLAUDE.md=*20000", "sub/deep/AGENTS.md=*16768"], [], [] },
        { ["AGENTS.md=*16000", "sub/CLAUDE.md=*16769"], [], [] },
        // A level with no AGENTS.md is no file of the chain, and the chain of a level skips it.
        { ["AGENTS.md=*16000", "a/b/AGENTS.md=*16769"], [], [Chain("a/b/AGENTS.md", 32769, "AGENTS.md (16000)", "a/b/AGENTS.md (16769)")] },
        // A symlinked AGENTS.md counts the bytes of its target, under its own name.
        { ["AGENTS.md=*16000", "docs/big.md=*16769"], ["sub/AGENTS.md=../docs/big.md"], [Chain("sub/AGENTS.md", 32769, "AGENTS.md (16000)", "sub/AGENTS.md (16769)")] },
        // A dangling AGENTS.md link counts 0 bytes: the chain stays at the cut-off, and the next byte below it is the cut.
        { ["AGENTS.md=*32768"], ["sub/AGENTS.md=missing.md"], [] },
        {
            ["AGENTS.md=*32768", "sub/deep/AGENTS.md=*1"],
            ["sub/AGENTS.md=missing.md"],
            [Chain("sub/deep/AGENTS.md", 32769, "AGENTS.md (32768)", "sub/AGENTS.md (0)", "sub/deep/AGENTS.md (1)")]
        },
        // The root alone: at the cut-off it is within it, one byte more is the cut, and the levels below it get no finding.
        { ["AGENTS.md=*32768"], [], [] },
        { ["AGENTS.md=*32769", "sub/AGENTS.md=*5"], [], [Chain("AGENTS.md", 32769, "AGENTS.md (32769)")] },
        // With no AGENTS.md at the root the chain starts at the first level that holds one.
        { ["sub/AGENTS.md=*32769"], [], [Chain("sub/AGENTS.md", 32769, "sub/AGENTS.md (32769)")] },
    };

    [Theory]
    [MemberData(nameof(ChainFixtures))]
    public async Task TheCodexChainIsCutOnTheLevelItPassesTheCutOffAsync(IEnumerable<string> files, IEnumerable<string> links, IEnumerable<string> findings)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(RepositoryChecks.Expanded(files), links);

        outcome.AssertRuleMessages(Rule, findings);
    }

    [Fact]
    public async Task ACodexChainFindingIsInTheMarkdownReportAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(["AGENTS.md=" + FixtureText.Of(16000), "sub/AGENTS.md=" + FixtureText.Of(16769)]);

        outcome.Run.AssertExit(1);
        Assert.Contains("## `SYD0004`", outcome.Run.Output, StringComparison.Ordinal);
        Assert.Contains("- `sub/AGENTS.md`:1: ", outcome.Run.Output, StringComparison.Ordinal);
    }

    // An on-demand file of 40,000 characters is within the cut-off, and one of 40,001 is past it, on the path the harness reads it by.
    [Theory]
    [InlineData(".claude/rules/scoped.md", ScopedFrontmatter)]
    [InlineData(".claude/rules/sub/scoped.md", ScopedFrontmatter)]
    [InlineData("sub/CLAUDE.md", "")]
    [InlineData("sub/.claude/CLAUDE.md", "")]
    public async Task AnOnDemandFileIsCutPast40000CharactersAsync(string path, string prefix)
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync(Agents, path + "=" + prefix + FixtureText.Of(40000 - prefix.Length));

        using (CheckedRepository atCutOff = await RepositoryChecks.CheckAsync(fixture))
        {
            atCutOff.AssertRuleMessages(Rule, []);
        }

        await fixture.TrackAsync(path, prefix + FixtureText.Of(40001 - prefix.Length));
        using CheckedRepository past = await RepositoryChecks.CheckAsync(fixture);

        past.AssertRuleMessages(Rule, [OnDemand(path, 40001)]);
    }

    // A character is a UTF-16 code unit of the decoded text: 40,000 'é' (80,000 bytes) are within the cut-off, a CRLF counts two and a byte
    // order mark none.
    [Theory]
    [InlineData("é", 40000, "", 0)]
    [InlineData("é", 40001, "", 40001)]
    [InlineData("a\r\n", 13333, "a", 0)]
    [InlineData("a\r\n", 13334, "", 40002)]
    [InlineData("a\n", 20000, "\uFEFF", 0)]
    [InlineData("a\n", 20000, "\uFEFFb", 40001)]
    public async Task AnOnDemandFileIsMeasuredInCharactersAsync(string unit, int count, string extra, int characters)
    {
        // The extra text goes first when it is a byte order mark, last otherwise.
        bool mark = extra.StartsWith('\uFEFF', StringComparison.Ordinal);
        string body = string.Concat(Enumerable.Repeat(unit, count));
        string content = mark ? extra + body : body + extra;

        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents, "sub/CLAUDE.md=" + content]);

        outcome.AssertRuleMessages(Rule, characters is 0 ? [] : [OnDemand("sub/CLAUDE.md", characters)]);
    }

    // The files a session reads at its start are no on-demand files: an unscoped rule, the entry files of the root and a tracked MEMORY.md
    // (which the harness does not read at all) are never a SYD0004 at 40,001 characters.
    [Theory]
    [InlineData(".claude/rules/unscoped.md")]
    [InlineData("CLAUDE.md")]
    [InlineData(".claude/CLAUDE.md")]
    [InlineData("MEMORY.md")]
    [InlineData("docs/MEMORY.md")]
    public async Task AStartSetFileOrAMemoryFileIsNoOnDemandFileAsync(string path)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync([Agents, path + "=" + FixtureText.Of(40001)]);

        outcome.AssertRuleMessages(Rule, []);
    }

    // Fixture repositories with the SYD0004 findings of their on-demand files.
    public static TheoryData<string[], string[], string[]> OnDemandFixtures { get; } = new()
    {
        // Two names of one file are one file: measured once, the finding on the first name in ordinal order.
        {
            [Agents, "docs/big.md=" + ScopedFrontmatter + "*39975"],
            [".claude/rules/b.md=../../docs/big.md", ".claude/rules/a.md=../../docs/big.md", "sub/CLAUDE.md=../docs/big.md"],
            [OnDemand(".claude/rules/a.md", 40001)]
        },
        // An on-demand file is measured on its own: the file it imports is not added to it.
        { [Agents, "sub/CLAUDE.md=@../docs/big.md\n", "docs/big.md=*39000"], [], [] },
        // A nested AGENTS.md that stands alone is the entry file of its level: past 40,000 characters it is an on-demand finding, next to
        // the finding of the Codex chain it passes as well (the two on one line, in the ordinal order of the message).
        {
            ["sub/AGENTS.md=*40001"],
            [],
            [OnDemand("sub/AGENTS.md", 40001), Chain("sub/AGENTS.md", 40001, "sub/AGENTS.md (40001)")]
        },
        // Each on-demand file past the cut-off is a finding of its own, in the order of the report.
        {
            [Agents, "a/CLAUDE.md=*40001", "b/.claude/CLAUDE.md=*40002"],
            [],
            [OnDemand("a/CLAUDE.md", 40001), OnDemand("b/.claude/CLAUDE.md", 40002)]
        },
    };

    [Theory]
    [MemberData(nameof(OnDemandFixtures))]
    public async Task EachOnDemandFileIsMeasuredOnceAsync(IEnumerable<string> files, IEnumerable<string> links, IEnumerable<string> findings)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(RepositoryChecks.Expanded(files), links);

        outcome.AssertRuleMessages(Rule, findings);
    }
}
