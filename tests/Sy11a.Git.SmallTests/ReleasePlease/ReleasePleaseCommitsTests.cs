using Sy11a.Git.ReleasePlease;

namespace Sy11a.Git.SmallTests.ReleasePlease;

/// <summary>
/// The split of a squash message into its conventional commits under the parse's time budget (#1245): a budget that is
/// gone ends the parse before the split, with the budget's own message, never the split regex's timeout.
/// </summary>
public sealed class ReleasePleaseCommitsTests
{
    [Fact]
    public void A_split_whose_budget_is_gone_throws_the_budgets_timeout_and_not_the_regex_timeout()
    {
        TimeoutException timeout = Assert.Throws<TimeoutException>(
            () => ReleasePleaseCommits.SplitMessages("fix: a\n\nfix: b", new ParseDeadline(TimeSpan.Zero)));

        Assert.Equal("the parse used up its time budget of 0 s", timeout.Message);
    }

    [Fact]
    public void A_split_without_a_deadline_returns_each_conventional_commit()
    {
        List<string> parts = ReleasePleaseCommits.SplitMessages("fix: a\n\nfix: b");

        Assert.Equal(["fix: a", "fix: b"], parts);
    }
}
