using static Sy11a.Docs.Tests.LinkTestSupport;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The files below tracked directory symbolic links (#781), through <c>check --full</c> on fixture repositories whose links are index
/// entries only: the harness loads <c>.claude/CLAUDE.md</c> of <c>.claude -> shared/claude</c>, so the inventory and the entry files see it
/// under that name, while a rule of the start set is named by its real path (ruling of the maintainer 2026-10-27, #947); a tracked
/// MEMORY.md is no part of the start set (ruling 2026-10-26). The listing is bounded (<c>LinkedPaths.MaxLinkedPaths</c>): one path over
/// the bound is the SY-LINKS tool problem, never a truncated listing.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class DirectoryLinkCheckTests
{
    private static readonly string[] _ruleLinks = [".claude/rules/a=../../shared/r", ".claude/rules/b=../../shared/r"];

    // `.claude -> shared/claude`: CLAUDE.md below it is in the Claude Code set under its linked path, rules/a.md under its real path, MEMORY.md is not.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task TheFilesBelowAClaudeDirectoryLinkAreInTheStartSetExceptMemoryAsync(int over)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Tracked("shared/claude/CLAUDE.md", 16000), Tracked("shared/claude/rules/a.md", 16768 + over), Tracked("shared/claude/MEMORY.md", 40000)],
            [".claude=shared/claude"]);

        outcome.AssertRuleMessages(
            Rule,
            over is 0 ? [] : [Over(".claude/CLAUDE.md", 32768 + over, Sized("shared/claude/rules/a.md", 16768 + over), Sized(".claude/CLAUDE.md", 16000))]);
    }

    // `.claude/rules -> ../shared/rules`: the unscoped rules below it count, a scoped one stays out of the set.
    [Theory]
    [InlineData("", true)]
    [InlineData("---\npaths:\n  - src/**\n---\n", false)]
    public async Task TheRulesBelowARulesDirectoryLinkAreInTheStartSetUnlessScopedAsync(string frontmatter, bool counted)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Agents, Tracked("shared/rules/a.md", 16000), Tracked("shared/rules/b.md", 16000), "shared/rules/s.md=" + frontmatter + StartSetCheckTests.Text(1000)],
            [".claude/rules=../shared/rules"]);

        outcome.AssertRuleMessages(
            Rule,
            counted ? [Over("AGENTS.md", 33009, Sized("shared/rules/a.md", 16000), Sized("shared/rules/b.md", 16000), Sized("shared/rules/s.md", 1000))] : []);
    }

    // A link inside the target to another tracked directory is expanded under its linked name, and the rule of the expansion is named by
    // its real path (ruling of the maintainer 2026-10-27, #947).
    [Fact]
    public async Task ANestedDirectoryLinkIsExpandedAndItsRuleIsNamedByItsRealPathAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Tracked("shared/claude/CLAUDE.md", 16000), Tracked("shared/other/n.md", 17000)],
            [".claude=shared/claude", "shared/claude/rules=../other"]);

        outcome.AssertRuleMessages(Rule, [Over(".claude/CLAUDE.md", 33000, Sized("shared/other/n.md", 17000), Sized(".claude/CLAUDE.md", 16000))]);
    }

    // Directory links that lead into each other end the walk, and the findings are those of the repository without the links.
    [Theory]
    [InlineData("d1/to2=../d2", "d2/to1=../d1")]
    [InlineData("d1/to2=../d2", "d1/self=.")]
    [InlineData("d1/to2=../d2", "d2/to1=../d1/to2")]
    public async Task ADirectoryLinkCycleEndsWithTheFindingsOfTheRepositoryWithoutItAsync(string first, string second)
    {
        string[] files = [Tracked("AGENTS.md", 40000), "d1/x.md=# x\n", "d2/y.md=# y\n"];

        using CheckedRepository without = await RepositoryChecks.CheckAsync(files);
        using CheckedRepository with = await RepositoryChecks.CheckAsync(files, [first, second]);

        Assert.Equal(without.Run.ExitCode, with.Run.ExitCode);
        Assert.Equal(without.Results(), ResultsExcept(with, "d1/to2", "d2/to1", "d1/self"));
    }

    // A link outside the repository, to an untracked directory or to a file lists nothing: the 40,000 bytes behind it are no part of the set.
    [Theory]
    [InlineData(".claude/rules=../../outside", null)]
    [InlineData(".claude/rules=../untracked", "untracked/r.md")]
    [InlineData(".claude/rules=../shared/one.md", null)]
    [InlineData(".claude/rules=../missing", null)]
    [InlineData(".claude/rules=../sub", null, "sub")]
    [InlineData(".claude/rules=../../shared", null)]
    [InlineData(".claude/rules=/shared", null)]
    [InlineData(".claude/rules=..\\shared", null)]
    public async Task ALinkThatNamesNoTrackedDirectoryAddsNothingAsync(string link, string? untrackedFile, string? gitlink = null)
    {
        string[] files = [Agents, Tracked("shared/one.md", 40000)];

        using GitFixture fixture = await GitFixture.CreateTrackingAsync(files);
        using CheckedRepository without = await RepositoryChecks.CheckAsync(fixture);
        string[] target = link.Split('=', 2);
        _ = await fixture.TrackAsAsync(Symlink, target[0], target[1]);
        if (gitlink is not null)
        {
            _ = await fixture.TrackAsAsync(Gitlink, gitlink, "not a commit");
        }

        if (untrackedFile is not null)
        {
            _ = fixture.Write(untrackedFile, StartSetCheckTests.Text(40000));
        }

        using CheckedRepository with = await RepositoryChecks.CheckAsync(fixture);

        Assert.DoesNotContain(with.Results(), result => result.StartsWith(Rule + " ", StringComparison.Ordinal));
        Assert.Equal(without.Results(), ResultsExcept(with, ".claude/rules", gitlink ?? ".claude/rules"));
    }

    // One real file below two directory links: the harness loads it under both names, and the Claude Code set counts it once, under its
    // real path (ruling of the maintainer 2026-10-27, #947): 16,509 bytes and clean; counted once per name, it would be 33,009 bytes.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ARealFileUnderTwoLinkedNamesCountsOnceAsync(int names)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Agents, Tracked("shared/r/x.md", 16500)],
            [.. _ruleLinks.Take(names)]);

        outcome.AssertRuleMessages(Rule, []);
    }

    // A rule reached through a link is named by its real path (ruling of the maintainer 2026-10-27, #947): the report names the file of
    // the index, and not the name below the link.
    [Fact]
    public async Task ARuleBelowALinkIsNamedByItsRealPathAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Agents, Tracked("shared/r/x.md", 33000)],
            [".claude/rules/a=../../shared/r"]);

        outcome.AssertRuleMessages(Rule, [Over("AGENTS.md", 33009, Sized("shared/r/x.md", 33000), Sized("AGENTS.md", 9))]);
    }

    // `.claude/rules -> ../c0` and c_i/n -> ../c_(i+1): the chain expands 8 links, so the rule of c7 (7 links below .claude/rules) is in
    // the start set and the rule of c8 (one link deeper) is not.
    [Theory]
    [InlineData(7, true)]
    [InlineData(8, false)]
    public async Task AChainOfDirectoryLinksStopsAfterEightLinksAsync(int level, bool counted)
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Agents, Tracked("c" + Number(level) + "/r.md", 40000), .. Enumerable.Range(0, 9).Select(index => "c" + Number(index) + "/keep.txt=x\n")],
            [".claude/rules=../c0", .. Enumerable.Range(0, 8).Select(index => "c" + Number(index) + "/n=../c" + Number(index + 1))]);

        outcome.AssertRuleMessages(Rule, counted ? [Over("AGENTS.md", 40009, Sized("c" + Number(level) + "/r.md", 40000), Sized("AGENTS.md", 9))] : []);
    }

    // No directory link: the report of a repository with a file link is the report of the checks alone (pinned, as before #781).
    [Fact]
    public async Task ARepositoryWithNoDirectoryLinkGivesTheReportItAlwaysGaveAsync()
    {
        using CheckedRepository outcome = await RepositoryChecks.CheckAsync(
            [Tracked("AGENTS.md", 16000), Tracked(".claude/rules/r1.md", 16000), Tracked(".claude/rules/r2.md", 1000)],
            ["CLAUDE.md=AGENTS.md"]);

        outcome.AssertMessages([Over("CLAUDE.md", 33000, Sized(".claude/rules/r1.md", 16000), Sized("AGENTS.md", 16000), Sized(".claude/rules/r2.md", 1000))]);
        Assert.DoesNotContain("SY-LINKS", outcome.Run.Output, StringComparison.Ordinal);
    }

    // The link L -> d with d holding `regular` files and `gitlinks` gitlinks: every file under L is spelled once and the bound counts it;
    // a gitlink is no file of this repository and is never spelled, but the scan of the listing counts it as one path.
    [Theory]
    [InlineData(Bound, 0, false)]
    [InlineData(Bound + 1, 0, true)]
    [InlineData(Bound - 1, 1, false)]
    [InlineData(Bound, 1, true)]
    public async Task TheListingStopsPastTheBoundAsync(int regular, int gitlinks, bool stops)
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        string file = await fixture.WriteBlobAsync("x\n");
        string link = await fixture.WriteBlobAsync("d");
        await fixture.TrackIndexEntriesAsync(
            Enumerable.Range(0, regular).Select(index => (Regular, file, "d/f" + Number(index) + ".dat"))
                .Concat(Enumerable.Range(0, gitlinks).Select(index => (Gitlink, file, "d/g" + Number(index))))
                .Append((Symlink, link, "L")));

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root).WaitAsync(CheckTimeBound, TimeProvider.System, TestContext.Current.CancellationToken);

        AssertStopped(run, stops);
    }

    // Directories d0..d8, each d_i holding `width` links to d_(i+1), and top -> d0: 3 wide, the walk spells about 34,000 paths and ends;
    // 5 wide, 5^8 = 390,625 paths under d0 alone, far past the bound, and the walk stops at it. Either way it ends within the time bound.
    [Theory]
    [InlineData(3, false)]
    [InlineData(5, true)]
    public async Task AWideDeepFanOutOfDirectoryLinksEndsAndStopsPastTheBoundAsync(int width, bool stops)
    {
        const int depth = 8;
        using GitFixture fixture = await GitFixture.CreateAsync();
        string file = await fixture.WriteBlobAsync("x\n");
        List<string> links = [];
        for (int level = 1; level <= depth; level++)
        {
            links.Add(await fixture.WriteBlobAsync("../d" + Number(level)));
        }

        string top = await fixture.WriteBlobAsync("d0");
        await fixture.TrackIndexEntriesAsync(
            Enumerable.Range(0, depth).SelectMany(level => Enumerable.Range(0, width).Select(slot => (Symlink, links[level], "d" + Number(level) + "/l" + Number(slot))))
                .Append((Regular, file, "d" + Number(depth) + "/f.dat"))
                .Append((Symlink, top, "top")));

        DocsRun run = await DocsRun.RunAsync("check", "--full", fixture.Root).WaitAsync(CheckTimeBound, TimeProvider.System, TestContext.Current.CancellationToken);

        AssertStopped(run, stops);
    }
}
