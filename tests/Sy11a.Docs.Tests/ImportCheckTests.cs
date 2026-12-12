using System.Text.Json;

namespace Sy11a.Docs.Tests;

/// <summary>
/// SYD0005, the <c>@</c> imports of every entry file, through <c>check --full</c> on fixture repositories (case 0009 R-030, R-022): a
/// target that does not resolve, leaves the repository or lies past 4 hops is a finding; cycles and code are not.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class ImportCheckTests
{
    // Fixture repositories (tracked files, index-only symbolic links) and their findings, as "rule path:line: message".
    public static TheoryData<string[], string[], string[]> Fixtures { get; } = new()
    {
        // A target the repository does not hold.
        { ["AGENTS.md=# Agents\n@missing.md\n"], [], ["SYD0005 AGENTS.md:2: @missing.md does not resolve to a tracked file"] },
        // The path is relative to the importing file.
        { ["AGENTS.md=@docs/a.md\n", "docs/a.md=@b.md\n", "docs/b.md=# B\n"], [], [] },
        { ["AGENTS.md=@docs/a.md\n", "docs/a.md=@b.md\n", "b.md=# B\n"], [], ["SYD0005 docs/a.md:1: @b.md does not resolve to a tracked file"] },
        { ["AGENTS.md=@docs/a.md\n", "docs/a.md=@../b.md\n", "b.md=# B\n"], [], [] },
        // A path that leaves the repository: above the root, at the root of the file system, at the home of the machine.
        { ["AGENTS.md=@../outside.md\n"], [], ["SYD0005 AGENTS.md:1: @../outside.md leaves the repository"] },
        { ["AGENTS.md=# Agents\n", "docs/AGENTS.md=# Docs\n\n@../../x.md\n"], [], ["SYD0005 docs/AGENTS.md:3: @../../x.md leaves the repository"] },
        { ["AGENTS.md=@/etc/hosts\n"], [], ["SYD0005 AGENTS.md:1: @/etc/hosts leaves the repository"] },
        { ["AGENTS.md=@~/.claude/CLAUDE.md\n"], [], ["SYD0005 AGENTS.md:1: @~/.claude/CLAUDE.md leaves the repository"] },
        // Four hops from the entry file are loaded, the fifth is a finding that names the entry file.
        { ["AGENTS.md=@a.md\n", "a.md=@b.md\n", "b.md=@c.md\n", "c.md=@d.md\n", "d.md=# D\n"], [], [] },
        {
            ["AGENTS.md=@a.md\n", "a.md=@b.md\n", "b.md=@c.md\n", "c.md=@d.md\n", "d.md=# D\n@e.md\n", "e.md=# E\n"],
            [],
            ["SYD0005 d.md:2: @e.md is 5 hops from AGENTS.md; Claude Code follows 4"]
        },
        // A pointer CLAUDE.md is one hop.
        {
            ["CLAUDE.md=@AGENTS.md\n", "AGENTS.md=@a.md\n", "a.md=@b.md\n", "b.md=@c.md\n", "c.md=@d.md\n", "d.md=# D\n"],
            [],
            ["SYD0005 c.md:1: @d.md is 5 hops from CLAUDE.md; Claude Code follows 4"]
        },
        // A CLAUDE.md symlink is no hop: the AGENTS.md it points at is loaded in its place.
        { ["AGENTS.md=@a.md\n", "a.md=@b.md\n", "b.md=@c.md\n", "c.md=@d.md\n", "d.md=# D\n"], ["CLAUDE.md=AGENTS.md"], [] },
        { ["AGENTS.md=# Agents\n@missing.md\n"], ["CLAUDE.md=AGENTS.md"], ["SYD0005 AGENTS.md:2: @missing.md does not resolve to a tracked file"] },
        // A cycle is clean: each file loads once.
        { ["AGENTS.md=@a.md\n", "a.md=@AGENTS.md\n"], [], [] },
        { ["AGENTS.md=@AGENTS.md\n"], [], [] },
        { ["AGENTS.md=@a.md\n", "a.md=@b.md\n", "b.md=@a.md\n@AGENTS.md\n"], [], [] },
        // An @ in a code span, fenced or indented code, or the frontmatter is no import.
        { ["AGENTS.md=Use `@x.md` here.\n\n```\n@y.md\n```\n\n~~~\n@w.md\n~~~\n\n    @z.md\n"], [], [] },
        { ["AGENTS.md=---\nsee: @nope.md\n---\n# Agents\n"], [], [] },
        // The import of a nested level is found.
        {
            ["AGENTS.md=# Root\n", "docs/AGENTS.md=# Docs\n@gone.md\n", "docs/CLAUDE.md=@AGENTS.md\n"],
            [],
            ["SYD0005 docs/AGENTS.md:2: @gone.md does not resolve to a tracked file"]
        },
        { ["AGENTS.md=# Root\n", "docs/AGENTS.md=# Docs\n@gone.md\n"], ["docs/CLAUDE.md=AGENTS.md"], ["SYD0005 docs/AGENTS.md:2: @gone.md does not resolve to a tracked file"] },
        // A finding that two levels reach is reported once.
        {
            ["AGENTS.md=@docs/shared.md\n", "docs/AGENTS.md=@shared.md\n", "docs/shared.md=# Shared\n@missing.md\n"],
            [],
            ["SYD0005 docs/shared.md:2: @missing.md does not resolve to a tracked file"]
        },
        // A symlink in the chain is followed and is no hop.
        { ["AGENTS.md=@a.md\n", "a.md=@b.md\n", "b.md=@c.md\n", "c.md=@link.md\n", "d.md=# D\n"], ["link.md=d.md"], [] },
        {
            ["AGENTS.md=@a.md\n", "a.md=@b.md\n", "b.md=@c.md\n", "c.md=@link.md\n", "d.md=@e.md\n", "e.md=# E\n"],
            ["link.md=d.md"],
            ["SYD0005 d.md:1: @e.md is 5 hops from AGENTS.md; Claude Code follows 4"]
        },
        { ["AGENTS.md=@docs/link.md\n", "notes/n.md=# N\n"], ["docs/link.md=../notes/n.md"], [] },
        // A dangling symlink, one that leaves the repository or a loop of links, reached through an import, is a finding at the import.
        { ["AGENTS.md=@link.md\n"], ["link.md=missing.md"], ["SYD0005 AGENTS.md:1: the symlink target 'missing.md' does not resolve to a tracked file"] },
        { ["AGENTS.md=@link.md\n"], ["link.md=../../outside.md"], ["SYD0005 AGENTS.md:1: the symlink target '../../outside.md' leaves the repository"] },
        { ["AGENTS.md=# Agents\n@l1.md\n"], ["l1.md=l2.md", "l2.md=l1.md"], ["SYD0005 AGENTS.md:2: the symlinks from 'l1.md' form a loop"] },
        // A control character of a symlink target is named as '?': the message stays one line.
        { ["AGENTS.md=@link.md\n"], ["link.md=mis\tsing\n.md"], ["SYD0005 AGENTS.md:1: the symlink target 'mis?sing?.md' does not resolve to a tracked file"] },
        { ["AGENTS.md=@link.md\n"], ["link.md=../\u0001out.md"], ["SYD0005 AGENTS.md:1: the symlink target '../?out.md' leaves the repository"] },
        // A chain of 8 links resolves; a chain of 9 is a loop.
        {
            ["AGENTS.md=@l1.md\n", "f.md=# F\n"],
            ["l1.md=l2.md", "l2.md=l3.md", "l3.md=l4.md", "l4.md=l5.md", "l5.md=l6.md", "l6.md=l7.md", "l7.md=l8.md", "l8.md=f.md"],
            []
        },
        {
            ["AGENTS.md=@c1.md\n", "g.md=# G\n"],
            ["c1.md=c2.md", "c2.md=c3.md", "c3.md=c4.md", "c4.md=c5.md", "c5.md=c6.md", "c6.md=c7.md", "c7.md=c8.md", "c8.md=c9.md", "c9.md=g.md"],
            ["SYD0005 AGENTS.md:1: the symlinks from 'c1.md' form a loop"]
        },
        // A chain of links is followed to the file at its end, and is no hop.
        { ["AGENTS.md=@l1.md\n", "f.md=# F\n"], ["l1.md=docs/l2.md", "docs/l2.md=../f.md"], [] },
        {
            ["AGENTS.md=@a.md\n", "a.md=@b.md\n", "b.md=@c.md\n", "c.md=@l1.md\n", "f.md=# F\n@missing.md\n"],
            ["l1.md=l2.md", "l2.md=f.md"],
            ["SYD0005 f.md:2: @missing.md does not resolve to a tracked file"]
        },
        // A link to a directory is followed: the path below the link is the path below its target.
        { ["AGENTS.md=@linkdir/x.md\n", "docs/x.md=# X\n"], ["linkdir=docs"], [] },
        { ["AGENTS.md=@root/docs/x.md\n", "docs/x.md=# X\n"], ["root=."], [] },
        { ["AGENTS.md=@a/c/x.md\n", "d/x.md=# X\n"], ["a=b", "b/c=../d"], [] },
        { ["AGENTS.md=@linkdir/l.md\n", "docs/x.md=# X\n"], ["linkdir=docs", "docs/l.md=x.md"], [] },
        // The file reached through a link to a directory imports from the directory of its target.
        {
            ["AGENTS.md=@linkdir/x.md\n", "docs/x.md=@y.md\n@gone.md\n", "docs/y.md=# Y\n"],
            ["linkdir=docs"],
            ["SYD0005 docs/x.md:2: @gone.md does not resolve to a tracked file"]
        },
        // A path below a link to a directory that names no tracked file, that leaves the repository, that loops or that lies below a
        // link to a file is a finding at the import; the target it names is the target of the link and the path below it.
        { ["AGENTS.md=@linkdir/missing.md\n", "docs/x.md=# X\n"], ["linkdir=docs"], ["SYD0005 AGENTS.md:1: the symlink target 'docs/missing.md' does not resolve to a tracked file"] },
        { ["AGENTS.md=@linkdir/x.md\n"], ["linkdir=../outside"], ["SYD0005 AGENTS.md:1: the symlink target '../outside' leaves the repository"] },
        { ["AGENTS.md=@a/x.md\n"], ["a=b", "b=a"], ["SYD0005 AGENTS.md:1: the symlinks from 'a/x.md' form a loop"] },
        { ["AGENTS.md=@d/x.md\n", "file.md=# F\n"], ["d=file.md"], ["SYD0005 AGENTS.md:1: the symlink target 'file.md/x.md' does not resolve to a tracked file"] },
        // A cycle closed at the fourth hop is clean: the file it leads back to is loaded already.
        { ["AGENTS.md=@a.md\n", "a.md=@b.md\n", "b.md=@c.md\n", "c.md=@d.md\n", "d.md=# D\n@AGENTS.md\n@b.md\n"], [], [] },
        // A diamond: x.md is reached at hop 2 and again at hop 5; it is loaded at hop 2, and the second import is no finding. The long path
        // is imported first, so a depth-first walk would reach x.md at hop 5 first and report it.
        {
            ["AGENTS.md=@p.md\n@a.md\n", "a.md=@x.md\n", "p.md=@q.md\n", "q.md=@r.md\n", "r.md=@s.md\n", "s.md=@x.md\n", "x.md=# X\n"],
            [],
            []
        },
        // An import past the hop limit that two levels reach at the same place is one finding, the first level's.
        {
            ["AGENTS.md=@docs/a.md\n", "docs/AGENTS.md=@a.md\n", "docs/a.md=@b.md\n", "docs/b.md=@c.md\n", "docs/c.md=@d.md\n", "docs/d.md=@e.md\n", "docs/e.md=# E\n"],
            [],
            ["SYD0005 docs/d.md:1: @e.md is 5 hops from AGENTS.md; Claude Code follows 4"]
        },
        // A .claude/CLAUDE.md is an entry of its own, and its imports resolve from its .claude/ directory. The file is also the project
        // file of the root in its second spelling (#736): a regular file with instructions of its own is a SYD0001 finding next to the
        // import findings, and the pointer file of the pair is clean.
        {
            ["AGENTS.md=# Agents\n", ".claude/CLAUDE.md=# Project\n@../AGENTS.md\n"],
            [],
            ["SYD0001 .claude/CLAUDE.md:1: .claude/CLAUDE.md and AGENTS.md are both instruction files: Claude Code reads only .claude/CLAUDE.md, opencode only AGENTS.md"]
        },
        { ["AGENTS.md=# Agents\n", ".claude/CLAUDE.md=@../AGENTS.md\n"], [], [] },
        {
            ["AGENTS.md=# Agents\n", ".claude/CLAUDE.md=# Project\n@AGENTS.md\n"],
            [],
            [
                "SYD0001 .claude/CLAUDE.md:1: .claude/CLAUDE.md and AGENTS.md are both instruction files: Claude Code reads only .claude/CLAUDE.md, opencode only AGENTS.md",
                "SYD0005 .claude/CLAUDE.md:2: @AGENTS.md does not resolve to a tracked file",
            ]
        },
        // The other files under .claude/ are no entry files: the import of a rule is not checked.
        { ["AGENTS.md=# Agents\n", ".claude/rules/x.md=# X\n@missing.md\n"], [], [] },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task TheImportsOfEveryEntryFileAreCheckedAsync(IEnumerable<string> files, IEnumerable<string> links, IEnumerable<string> findings)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(files, links);

        outcome.AssertMessages(findings);
    }

    // Fixture repositories (tracked files, index-only symbolic links) whose entry file is a link that points at no file, with all their
    // findings as "rule path:line: message" (#774): SYD0001 owns the broken link of the entry file of a level, so SYD0005 does not report
    // it again when SYD0001 reports the CLAUDE.md or AGENTS.md of that level, and keeps it otherwise (fail closed); the project file of a
    // level in its second spelling belongs to SYD0001 the same way (#736), and every finding at an import stays SYD0005's.
    public static TheoryData<string[], string[], string[]> BrokenEntryLinkFixtures { get; } = new()
    {
        // An AGENTS.md alone that points at no file: the SYD0001 finding, and no second SYD0005 at AGENTS.md:1.
        {
            [],
            ["AGENTS.md=missing.md"],
            ["SYD0001 AGENTS.md:1: AGENTS.md is a symlink, and the symlink target 'missing.md' does not resolve to a tracked file: AGENTS.md is no entry file of this level"]
        },
        // A CLAUDE.md link to the broken AGENTS.md: the SYD0001 finding on AGENTS.md, and no SYD0005 at CLAUDE.md:1 that names its target.
        {
            [],
            ["CLAUDE.md=AGENTS.md", "AGENTS.md=missing.md"],
            ["SYD0001 AGENTS.md:1: AGENTS.md is a symlink, and the symlink target 'missing.md' does not resolve to a tracked file: AGENTS.md is no entry file of this level"]
        },
        // A pointer CLAUDE.md that imports the broken AGENTS.md: the import does not resolve, a finding at the import, next to SYD0001.
        {
            ["CLAUDE.md=@AGENTS.md\n"],
            ["AGENTS.md=missing.md"],
            [
                "SYD0001 AGENTS.md:1: AGENTS.md is a symlink, and the symlink target 'missing.md' does not resolve to a tracked file: AGENTS.md is no entry file of this level",
                "SYD0005 CLAUDE.md:1: the symlink target 'missing.md' does not resolve to a tracked file",
            ]
        },
        // A .claude/CLAUDE.md that points at no file: SYD0001 judges the form of the link of the project file (#736), so the finding of
        // the link is SYD0001's, and SYD0005 does not report it again.
        {
            ["AGENTS.md=# Agents\n", "CLAUDE.md=@AGENTS.md\n"],
            [".claude/CLAUDE.md=missing.md"],
            ["SYD0001 .claude/CLAUDE.md:1: .claude/CLAUDE.md is a symlink to 'missing.md': the target must be exactly ../AGENTS.md"]
        },
        // AGENTS.md reaches f.md in 8 links, so SYD0001 is clean; CLAUDE.md needs 9, a loop that SYD0001 does not report: the finding stays
        // SYD0005's, on CLAUDE.md (fail closed).
        {
            ["f.md=# F\n"],
            ["CLAUDE.md=AGENTS.md", "AGENTS.md=l2.md", "l2.md=l3.md", "l3.md=l4.md", "l4.md=l5.md", "l5.md=l6.md", "l6.md=l7.md", "l7.md=l8.md", "l8.md=f.md"],
            ["SYD0005 CLAUDE.md:1: the symlinks from 'CLAUDE.md' form a loop"]
        },
        // The same chain with a broken import in f.md: the closure of CLAUDE.md is empty, so only the loop is found, and the gate fails.
        {
            ["f.md=# F\n@missing.md\n"],
            ["CLAUDE.md=AGENTS.md", "AGENTS.md=l2.md", "l2.md=l3.md", "l3.md=l4.md", "l4.md=l5.md", "l5.md=l6.md", "l6.md=l7.md", "l7.md=l8.md", "l8.md=f.md"],
            ["SYD0005 CLAUDE.md:1: the symlinks from 'CLAUDE.md' form a loop"]
        },
    };

    [Theory]
    [MemberData(nameof(BrokenEntryLinkFixtures))]
    public async Task ABrokenEntryLinkIsReportedByTheRuleThatOwnsItAsync(IEnumerable<string> files, IEnumerable<string> links, IEnumerable<string> findings)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(files, links);

        outcome.AssertMessages(findings);
    }

    // Fixture repositories (tracked files, index-only symbolic links) with one broken entry link, and the one result it is, as
    // "rule path line" (#774): the gate fails on each shape, and exactly once. A CLAUDE.md link with no AGENTS.md next to it is not here:
    // the "has no AGENTS.md" finding is not about the link, so SYD0005 reports the link too (#785, see LinkBesideOtherFindingFixtures).
    public static TheoryData<string[], string[], string> OneBrokenEntryFixtures { get; } = new()
    {
        { [], ["AGENTS.md=missing.md"], "SYD0001 AGENTS.md 1" },
        { [], ["CLAUDE.md=AGENTS.md", "AGENTS.md=missing.md"], "SYD0001 AGENTS.md 1" },
        { ["AGENTS.md=# Agents\n", "CLAUDE.md=@AGENTS.md\n"], [".claude/CLAUDE.md=missing.md"], "SYD0001 .claude/CLAUDE.md 1" },
        { ["AGENTS.md=# Agents\n"], ["CLAUDE.md=../out.md"], "SYD0001 CLAUDE.md 1" },
        { ["AGENTS.md=# Agents\n", "CLAUDE.md=@AGENTS.md\n"], ["docs/AGENTS.md=missing.md"], "SYD0001 docs/AGENTS.md 1" },
        { ["f.md=# F\n"], ["CLAUDE.md=AGENTS.md", "AGENTS.md=l2.md", "l2.md=l3.md", "l3.md=l4.md", "l4.md=l5.md", "l5.md=l6.md", "l6.md=l7.md", "l7.md=l8.md", "l8.md=f.md"], "SYD0005 CLAUDE.md 1" },
    };

    [Theory]
    [MemberData(nameof(OneBrokenEntryFixtures))]
    public async Task EachBrokenEntryLinkFailsTheGateExactlyOnceAsync(IEnumerable<string> files, IEnumerable<string> links, string result)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(files, links);

        outcome.Run.AssertExit(1);
        Assert.Equal([result], outcome.Results(), StringComparer.Ordinal);
        JsonElement region = Assert.Single(DocsRun.Results(outcome.Sarif).EnumerateArray()).GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("region");
        Assert.Equal(1, region.GetProperty("startLine").GetInt32());
    }

    private const string PointerForm = """{"schemaVersion": 1, "docs": {"claudeMdForm": "pointer"}}""";

    private static readonly string[] _nineLinkChain = ["CLAUDE.md=AGENTS.md", "AGENTS.md=l2.md", "l2.md=l3.md", "l3.md=l4.md", "l4.md=l5.md", "l5.md=l6.md", "l6.md=l7.md", "l7.md=l8.md", "l8.md=f.md"];

    private const string PointerOnly = "SYD0001 CLAUDE.md:1: CLAUDE.md is a symlink to AGENTS.md, and claudeMdForm allows only the pointer form";
    private const string ClaudeLoop = "SYD0005 CLAUDE.md:1: the symlinks from 'CLAUDE.md' form a loop";
    private const string NoAgents = "SYD0001 CLAUDE.md:1: CLAUDE.md has no AGENTS.md next to it: Codex and opencode do not read CLAUDE.md";
    private const string AgentsMissing = "SYD0001 AGENTS.md:1: AGENTS.md is a symlink, and the symlink target 'missing.md' does not resolve to a tracked file: AGENTS.md is no entry file of this level";

    // Fixture repositories (tracked files, index-only symbolic links, gitlinks), the settings text (null: none) and all their findings as
    // "rule path:line: message" (#785): SYD0001 owns the broken link of a level's entry file only with a finding that is about a link (the
    // AGENTS.md link finding, the CLAUDE.md target finding). Another SYD0001 finding on the level, here the claudeMdForm narrowing and the
    // "has no AGENTS.md" finding, leaves the SYD0005 finding of the broken link in place. The other SYD0001 findings (both instruction
    // files, an empty CLAUDE.md) need a CLAUDE.md that is a regular file, which has no link to break: they cannot meet a broken entry link.
    public static TheoryData<string[], string[], string[], string?, string[]> LinkBesideOtherFindingFixtures { get; } = new()
    {
        // The issue: a pointer form with the 9-link chain. AGENTS.md reaches f.md in 8 links, so only the CLAUDE.md link is the loop.
        { ["f.md=# F\n"], [], _nineLinkChain, PointerForm, [PointerOnly, ClaudeLoop] },
        // The same chain without a setting that narrows: the loop alone.
        { ["f.md=# F\n"], [], _nineLinkChain, null, [ClaudeLoop] },
        // The pointer form with a link that resolves: the narrowing alone, there is no broken link.
        { ["f.md=# F\n"], [], ["CLAUDE.md=AGENTS.md", "AGENTS.md=f.md"], PointerForm, [PointerOnly] },
        // The pointer form with a broken AGENTS.md: the finding of the AGENTS.md link owns the level, reported once.
        { [], [], ["CLAUDE.md=AGENTS.md", "AGENTS.md=missing.md"], PointerForm, [AgentsMissing] },
        // A CLAUDE.md alone that is a broken link: both findings.
        { [], [], ["CLAUDE.md=missing.md"], null, [NoAgents, "SYD0005 CLAUDE.md:1: the symlink target 'missing.md' does not resolve to a tracked file"] },
        { [], [], ["CLAUDE.md=CLAUDE.md"], null, [NoAgents, ClaudeLoop] },
        // A gitlink named AGENTS.md does not count as the AGENTS.md, so the link to it is broken.
        { [], ["AGENTS.md"], ["CLAUDE.md=AGENTS.md"], null, [NoAgents, "SYD0005 CLAUDE.md:1: the symlink target 'AGENTS.md' does not resolve to a tracked file"] },
        // The finding of the CLAUDE.md target is about the link: SYD0005 steps aside, and a link that points at no file is reported once.
        { ["AGENTS.md=# Agents\n"], [], ["CLAUDE.md=missing.md"], null, ["SYD0001 CLAUDE.md:1: CLAUDE.md is a symlink to 'missing.md': the target must be exactly AGENTS.md"] },
        // Every level is judged on its own: the narrowing and the loop at the root, the broken AGENTS.md link below it (the report lists
        // the SYD0001 findings before the SYD0005 ones).
        {
            ["f.md=# F\n", "docs/CLAUDE.md=@AGENTS.md\n"],
            [],
            [.. _nineLinkChain, "docs/AGENTS.md=missing.md"],
            PointerForm,
            [PointerOnly, "SYD0001 docs/AGENTS.md:1: AGENTS.md is a symlink, and the symlink target 'missing.md' does not resolve to a tracked file: AGENTS.md is no entry file of this level", ClaudeLoop, "SYD0005 docs/CLAUDE.md:1: the symlink target 'missing.md' does not resolve to a tracked file"]
        },
    };

    [Theory]
    [MemberData(nameof(LinkBesideOtherFindingFixtures))]
    public async Task ABrokenEntryLinkIsReportedBesideASyd0001FindingThatIsNotAboutItAsync(
        IEnumerable<string> files,
        IEnumerable<string> gitlinks,
        IEnumerable<string> links,
        string? settings,
        IEnumerable<string> findings)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(files, links, settings, gitlinks);

        outcome.AssertMessages(findings);
    }

    // The issue's case, with the loop in the report: the message of the loop is shown once, at the link, and not again for the file it
    // leads to.
    [Fact]
    public async Task TheLoopOfAPointerFormLinkIsShownOnceAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(["f.md=# F\n"], _nineLinkChain, PointerForm);

        outcome.Run.AssertExit(1);
        _ = Assert.Single(outcome.Messages(), message => message.Contains("form a loop", StringComparison.Ordinal));
        Assert.Equal(1, outcome.Run.Output.Split("form a loop").Length - 1);
    }

    // A gitlink is no link to a directory of this repository: a path below it does not resolve.
    [Fact]
    public async Task AnImportBelowAGitlinkDoesNotResolveAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(["AGENTS.md=@sub/x.md\n"], gitlinks: ["sub"]);

        outcome.AssertRuleMessages("SYD0005", ["SYD0005 AGENTS.md:1: @sub/x.md does not resolve to a tracked file"]);
    }

    [Fact]
    public async Task AnImportOfAnUntrackedFileIsAFindingAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("AGENTS.md=@local.md\n");
        fixture.WriteAll("local.md=# on the disk only\n");

        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(fixture);

        outcome.AssertMessages(["SYD0005 AGENTS.md:1: @local.md does not resolve to a tracked file"]);
    }

    [Fact]
    public async Task TheFindingStandsAtTheImportWithTheRuleInTheReportAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(["AGENTS.md=# Agents\n\nRead  @missing.md first.\n"]);

        outcome.Run.AssertExit(1);
        Assert.Contains("## `SYD0005`", outcome.Run.Output, StringComparison.Ordinal);
        Assert.Contains("- `AGENTS.md`:3: @missing.md does not resolve to a tracked file", outcome.Run.Output, StringComparison.Ordinal);
        JsonElement result = Assert.Single(DocsRun.Results(outcome.Sarif).EnumerateArray());
        JsonElement region = result.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("region");
        Assert.Equal((3, 7), (region.GetProperty("startLine").GetInt32(), region.GetProperty("startColumn").GetInt32()));
        Assert.Equal(["SYD0005"], DocsRun.Rules(outcome.Sarif).EnumerateArray().Select(rule => rule.GetProperty("id").GetString()), StringComparer.Ordinal);
    }
}
