using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The grammars of the two dialects and the bot exemptions (0010 R-012, R-030, R-031): what a title and a branch must look like.
/// </summary>
public sealed class DialectsTests
{
    [Theory]
    [InlineData("feat: x")]
    [InlineData("fix: x")]
    [InlineData("docs: x")]
    [InlineData("test: x")]
    [InlineData("ci: x")]
    [InlineData("build: x")]
    [InlineData("chore: x")]
    [InlineData("refactor: x")]
    [InlineData("perf: x")]
    [InlineData("revert: x")]
    [InlineData("style: x")]
    [InlineData("feat(git): scope")]
    [InlineData("docs(0005,0003): two scopes")]
    [InlineData("docs(0005, 0003): two scopes with a space")]
    [InlineData("feat!: breaking")]
    [InlineData("feat(git)!: breaking with a scope")]
    public void A_conventional_title_is_accepted(string title)
        => Assert.True(Dialects.IsConventionalTitle(title));

    [Theory]
    [InlineData("feat: ")]
    [InlineData("feat:")]
    [InlineData("feat:   ")]
    [InlineData("update")]
    [InlineData("wip: x")]
    [InlineData("Feat: x")]
    [InlineData("feat x")]
    [InlineData("feat:x")]
    [InlineData("feat(): x")]
    [InlineData("feat(a b): x")]
    [InlineData("feat(a,): x")]
    [InlineData("BL-1: x")]
    [InlineData("")]
    public void A_title_that_is_not_conventional_is_refused(string title)
        => Assert.False(Dialects.IsConventionalTitle(title));

    [Fact]
    public void The_eleven_types_of_the_dialect_are_the_ones_of_R_030()
    {
        Assert.Equal(
            ["feat", "fix", "docs", "test", "ci", "build", "chore", "refactor", "perf", "revert", "style"],
            Dialects.ConventionalTypes);
    }

    [Theory]
    [InlineData("feat/x")]
    [InlineData("fix/x")]
    [InlineData("docs/x")]
    [InlineData("test/x")]
    [InlineData("ci/x")]
    [InlineData("build/x")]
    [InlineData("chore/x")]
    [InlineData("refactor/x")]
    [InlineData("perf/x")]
    [InlineData("revert/x")]
    [InlineData("style/x")]
    [InlineData("feature/0010-dialects")]
    [InlineData("research/some-topic")]
    [InlineData("fix/nested/slug")]
    [InlineData("feature/v1.2-x")]
    public void A_conventional_branch_is_accepted(string branch)
        => Assert.True(Dialects.IsConventionalBranch(branch));

    [Theory]
    [InlineData("Feat/x")]
    [InlineData("feat/X")]
    [InlineData("feat/my_slug")]
    [InlineData("feat/")]
    [InlineData("feat//x")]
    [InlineData("feat/x/")]
    [InlineData("wip/x")]
    [InlineData("wip")]
    [InlineData("master")]
    [InlineData("test")]
    [InlineData("bl/279-x")]
    [InlineData("")]
    public void A_branch_that_is_not_conventional_is_refused(string branch)
        => Assert.False(Dialects.IsConventionalBranch(branch));

    [Theory]
    [InlineData("feat", true)]
    [InlineData("feature", true)]
    [InlineData("research", true)]
    [InlineData("wip", false)]
    [InlineData("bl", false)]
    [InlineData("Feat", false)]
    public void The_branch_prefixes_are_the_types_and_feature_and_research(string prefix, bool expected)
        => Assert.Equal(expected, Dialects.IsConventionalBranchPrefix(prefix));

    [Fact]
    public void A_backlog_title_gives_its_key()
        => Assert.Equal([1], Dialects.BacklogTitleKeys("BL-1: x"));

    [Fact]
    public void Keys_joined_by_a_plus_are_returned_in_order()
        => Assert.Equal([153, 154], Dialects.BacklogTitleKeys("BL-153 + BL-154: resolver root"));

    [Fact]
    public void Keys_joined_by_a_comma_are_returned_in_order()
        => Assert.Equal([2, 1], Dialects.BacklogTitleKeys("BL-2, BL-1: x"));

    [Theory]
    [InlineData("bl-1: x")]
    [InlineData("BL-1 x")]
    [InlineData("BL-1:x")]
    [InlineData("BL-1: ")]
    [InlineData("BL-: x")]
    [InlineData("BL-1 BL-2: x")]
    [InlineData("feat: x")]
    [InlineData("BL-99999999999: x")]
    public void A_title_that_is_not_a_backlog_title_has_no_keys(string title)
        => Assert.Null(Dialects.BacklogTitleKeys(title));

    [Fact]
    public void A_backlog_branch_gives_its_key()
        => Assert.Equal(279, Dialects.BacklogBranchKey("bl/279-resolver-root"));

    [Theory]
    [InlineData("bl/x")]
    [InlineData("bl/279")]
    [InlineData("bl/279-")]
    [InlineData("BL/279-x")]
    [InlineData("feat/279-x")]
    [InlineData("bl/279-X")]
    [InlineData("bl/99999999999-x")]
    public void A_branch_that_is_not_a_backlog_branch_has_no_key(string branch)
        => Assert.Null(Dialects.BacklogBranchKey(branch));

    [Theory]
    [InlineData("release-please--branches--master", null)]
    [InlineData("dependabot/nuget/x", null)]
    [InlineData("feat/x", "chore(master): release 0.30.1")]
    [InlineData(null, "chore(master): release 0.30.1")]
    [InlineData("anything", "chore(0.x): release 1.0.0-rc.1")]
    [InlineData("anything", "chore(master): release 1.0.0+build.5")]
    [InlineData("anything", "chore(master): release 2.1.0-rc.1.x-y+20260101")]
    public void A_bot_pull_request_is_exempt(string? branch, string? title)
        => Assert.True(Dialects.IsBotExempt(branch, title));

    [Theory]
    [InlineData("feat/x", "feat: x")]
    [InlineData("my-dependabot/x", null)]
    [InlineData("feat/x", "chore(master): release")]
    [InlineData("feat/x", "chore: release 1.0.0")]
    [InlineData("feat/x", "chore(master): release the hounds")]
    [InlineData("feat/x", "chore(master): release v1.0.0")]
    [InlineData("feat/x", "chore(master): release 1.0")]
    [InlineData("feat/x", "chore(master): release 1.0.0 now")]
    [InlineData("feat/x", "chore(master): release 1.0.0-")]
    [InlineData("feat/x", "chore(master): release 1.0.0+")]
    [InlineData(null, null)]
    public void A_human_pull_request_is_not_exempt(string? branch, string? title)
        => Assert.False(Dialects.IsBotExempt(branch, title));

    [Theory]
    [InlineData("backlog", "backlog")]
    [InlineData("conventional", "conventional")]
    [InlineData(null, "conventional")]
    [InlineData("Backlog", "conventional")]
    public void The_dialect_is_conventional_unless_the_file_names_backlog(string? name, string expected)
        => Assert.Equal(expected, Dialects.DialectOf(name));
}
