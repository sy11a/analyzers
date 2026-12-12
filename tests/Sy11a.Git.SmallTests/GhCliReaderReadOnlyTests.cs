using Sy11a.Git.Inputs;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The read-only GitHub of the gate (0010 R-005): the list is exact. Only <c>pr view &lt;digits&gt; --json &lt;the fields&gt;</c>
/// and <c>api repos/&lt;owner&gt;/&lt;repo&gt;/issues/&lt;digits&gt;</c> reach gh.
/// </summary>
public sealed class GhCliReaderReadOnlyTests
{
    [Theory]
    [InlineData("pr", "view", "5", "--json", GhCliReader.PullRequestFields)]
    [InlineData("pr", "view", "123456", "--json", GhCliReader.PullRequestFields)]
    [InlineData("api", "repos/{owner}/{repo}/issues/5")]
    [InlineData("api", "repos/o/r/issues/5")]
    [InlineData("api", "repos/sy11a/sy11a_analyzers/issues/42")]
    [InlineData("api", "repos/a.b/c-d.e_f/issues/7")]
    public void The_exact_call_the_reader_builds_passes(params string[] arguments)
        => Assert.True(GhCliReader.IsReadOnlyCall(arguments));

    [Theory]
    [InlineData("pr", "view", "5", "--json", "number,title")]
    [InlineData("pr", "view", "5")]
    [InlineData("pr", "view", "5", "--json")]
    [InlineData("pr", "view", "x", "--json", GhCliReader.PullRequestFields)]
    [InlineData("pr", "view", "-5", "--json", GhCliReader.PullRequestFields)]
    [InlineData("pr", "view", "", "--json", GhCliReader.PullRequestFields)]
    [InlineData("pr", "view", "5", "--json", GhCliReader.PullRequestFields, "--web")]
    [InlineData("pr", "view", "5", "--json", GhCliReader.PullRequestFields, "--jq", ".")]
    [InlineData("pr", "view", "5", "--web")]
    [InlineData("api", "-X", "GET", "repos/o/r/issues/5")]
    [InlineData("api", "--method", "get", "repos/o/r/issues/5")]
    [InlineData("api", "--method=GET", "repos/o/r/issues/5")]
    [InlineData("api", "-XGET", "repos/o/r/issues/5")]
    [InlineData("api", "repos/o/r/issues/5", "--method", "GET")]
    [InlineData("api", "repos/o/r/issues/")]
    [InlineData("api", "repos/o/r/issues/5x")]
    [InlineData("api", "repos/o/r/pulls/5")]
    [InlineData("api", "repos/o/r/issues/5/comments")]
    [InlineData("api", "repos/o/r/x/issues/5")]
    [InlineData("api", "repos//r/issues/5")]
    [InlineData("api", "repos/o//issues/5")]
    [InlineData("api", "repos/o/issues/5")]
    [InlineData("api", "repos/../r/issues/5")]
    [InlineData("api", "repos/o/../issues/5")]
    [InlineData("api", "repos/./r/issues/5")]
    [InlineData("api", "repos/o/r?x=1/issues/5")]
    [InlineData("api", "repos/o#/r/issues/5")]
    [InlineData("api", "repos/o r/x/issues/5")]
    [InlineData("api", "repos/o/r%2f/issues/5")]
    [InlineData("api", "user/repos")]
    [InlineData("api", "graphql")]
    [InlineData("api")]
    public void A_call_that_is_not_one_of_the_two_exact_shapes_fails(params string[] arguments)
        => Assert.False(GhCliReader.IsReadOnlyCall(arguments));

    [Theory]
    [InlineData("pr", "edit", "5", "--title", "x")]
    [InlineData("pr", "merge", "5")]
    [InlineData("pr", "create")]
    [InlineData("pr", "close", "5")]
    [InlineData("issue", "close", "5")]
    [InlineData("issue", "view", "5")]
    [InlineData("api", "-X", "POST", "repos/o/r/issues")]
    [InlineData("api", "--method", "DELETE", "repos/o/r/issues/5")]
    [InlineData("api", "--method=PATCH", "repos/o/r/issues/5")]
    [InlineData("api", "-XPUT", "repos/o/r/issues/5")]
    [InlineData("api", "-f", "x=y", "repos/o/r/issues")]
    [InlineData("api", "-F", "x=y", "repos/o/r/issues")]
    [InlineData("api", "--field", "x=y", "repos/o/r/issues")]
    [InlineData("api", "--raw-field", "x=y", "repos/o/r/issues")]
    [InlineData("api", "--input", "f", "repos/o/r/issues")]
    [InlineData("api", "-fk=v", "repos/o/r/issues/5")]
    [InlineData("api", "-Fk=v", "repos/o/r/issues/5")]
    [InlineData("api", "--field=k=v", "repos/o/r/issues/5")]
    [InlineData("api", "--raw-field=k=v", "repos/o/r/issues/5")]
    [InlineData("api", "--input=f", "repos/o/r/issues/5")]
    [InlineData("api", "repos/o/r/issues/5", "-fk=v")]
    [InlineData("api", "repos/o/r/issues/5", "--input=f")]
    [InlineData("api", "-X")]
    [InlineData("pr")]
    [InlineData("auth", "login")]
    [InlineData("repo", "delete")]
    public void A_write_call_or_an_unknown_call_fails(params string[] arguments)
        => Assert.False(GhCliReader.IsReadOnlyCall(arguments));

    [Fact]
    public void An_empty_call_fails()
        => Assert.False(GhCliReader.IsReadOnlyCall([]));
}
