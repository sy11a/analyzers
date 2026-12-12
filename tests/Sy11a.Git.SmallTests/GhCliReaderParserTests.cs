using System.Text.Json;
using Sy11a.Git.Inputs;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// What the gh reader makes of gh's answers (0010 R-011): the pull request text from <c>gh pr view --json</c>, and the words of a
/// failing gh sorted into "there is none" and "cannot be asked" with the reason.
/// </summary>
public sealed class GhCliReaderParserTests
{
    [Fact]
    public void A_pull_request_is_read_from_the_json_gh_prints()
    {
        const string Json =
            "{\"number\":7,\"title\":\"feat: add a\",\"body\":\"What and how.\\n\\nCloses #3\",\"baseRefName\":\"release\",\"headRefName\":\"feature/x\",\"state\":\"OPEN\"}";

        PullRequestText text = GhCliReader.ParsePullRequest(Json);

        Assert.Equal(7, text.Number);
        Assert.Equal("feat: add a", text.Title);
        Assert.Equal("What and how.\n\nCloses #3", text.Body);
        Assert.Equal("release", text.BaseRef);
        Assert.Equal("feature/x", text.HeadRef);
        Assert.Equal("OPEN", text.State);
    }

    [Fact]
    public void A_pull_request_with_null_fields_reads_empty_text_and_no_refs()
    {
        PullRequestText text = GhCliReader.ParsePullRequest(
            "{\"number\":7,\"title\":null,\"body\":null,\"baseRefName\":null,\"headRefName\":null,\"state\":null}");

        Assert.Equal(7, text.Number);
        Assert.Equal(string.Empty, text.Title);
        Assert.Equal(string.Empty, text.Body);
        Assert.Null(text.BaseRef);
        Assert.Null(text.HeadRef);
        Assert.Null(text.State);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("not json")]
    [InlineData("")]
    public void Json_that_is_not_a_pull_request_object_throws_a_json_exception(string json)
        => _ = Assert.ThrowsAny<JsonException>(() => GhCliReader.ParsePullRequest(json));

    [Fact]
    public void An_issue_with_a_pull_request_property_is_a_pull_request()
        => Assert.True(GhCliReader.IsPullRequest("{\"number\":7,\"pull_request\":{\"url\":\"u\"}}"));

    [Fact]
    public void An_issue_without_a_pull_request_property_is_not_a_pull_request()
        => Assert.False(GhCliReader.IsPullRequest("{\"number\":7,\"title\":\"an issue\"}"));

    [Fact]
    public void An_issue_answer_that_is_not_an_object_throws_a_json_exception()
        => _ = Assert.ThrowsAny<JsonException>(() => GhCliReader.IsPullRequest("[]"));

    [Theory]
    [InlineData("GraphQL: Could not resolve to a PullRequest with the number of 99. HTTP 404: Not Found")]
    [InlineData("gh: Not Found (HTTP 404)")]
    [InlineData("http 404")]
    [InlineData("Could not resolve to a PullRequest with the number of 5.")]
    [InlineData("gh: Not Found (HTTP 404)\n{\"message\":\"Not Found\",\"documentation_url\":\"https://docs.github.com/rest/issues/issues#get-an-issue\"}")]
    public void The_words_of_a_missing_pull_request_are_not_found(string text)
        => Assert.True(GhCliReader.IsNotFound(text));

    [Theory]
    [InlineData("error connecting to api.github.com: dial tcp: lookup api.github.com: no such host")]
    [InlineData("could not resolve host: api.github.com")]
    [InlineData("connection refused")]
    [InlineData("To get started with GitHub CLI, please run:  gh auth login")]
    [InlineData("")]
    [InlineData("Not Found")]
    [InlineData("Could not resolve to a Repository with the name 'o/r'.")]
    [InlineData("gh: Not Found (HTTP 404)\n{\"message\":\"Not Found\",\"documentation_url\":\"https://docs.github.com/rest/repos/repos#get-a-repository\"}")]
    public void The_words_of_an_unreachable_github_are_not_not_found(string text)
        => Assert.False(GhCliReader.IsNotFound(text));

    [Theory]
    [InlineData("To get started with GitHub CLI, please run:  gh auth login")]
    [InlineData("You are not logged in to any GitHub hosts")]
    [InlineData("gh: authentication required")]
    [InlineData("set the GH_TOKEN environment variable")]
    public void The_words_of_a_missing_login_are_an_authentication_failure(string text)
        => Assert.True(GhCliReader.IsAuthenticationFailure(text));

    [Theory]
    [InlineData("could not resolve host: api.github.com")]
    [InlineData("connection refused")]
    [InlineData("HTTP 404: Not Found")]
    public void Other_words_are_not_an_authentication_failure(string text)
        => Assert.False(GhCliReader.IsAuthenticationFailure(text));

    private const string NoRemoteText =
        "none of the git remotes configured for this repository point to a known GitHub host. "
        + "To tell gh about a new GitHub host, please use `gh auth login`";

    [Fact]
    public void The_hint_of_a_repository_without_a_github_remote_is_not_an_authentication_failure()
        => Assert.False(GhCliReader.IsAuthenticationFailure(NoRemoteText));

    [Fact]
    public void The_reason_of_a_repository_without_a_github_remote_names_the_remote()
    {
        string reason = GhCliReader.Reason(NoRemoteText + "\n", 1);

        Assert.StartsWith("no git remote points to a GitHub host: ", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("not authenticated", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void The_reason_of_a_missing_login_names_it_and_carries_the_first_line()
    {
        string reason = GhCliReader.Reason("\n  You are not logged in to any GitHub hosts  \nRun gh auth login\n", 4);

        Assert.Equal("gh is not authenticated: You are not logged in to any GitHub hosts", reason);
    }

    [Theory]
    [InlineData("could not resolve host: api.github.com\nmore", "could not resolve host: api.github.com")]
    [InlineData("\n\n  connection refused  \nmore", "connection refused")]
    public void The_reason_of_an_unreachable_github_is_the_first_line(string text, string expected)
        => Assert.Equal(expected, GhCliReader.Reason(text, 1));

    [Theory]
    [InlineData("", 3, "gh exited with code 3")]
    [InlineData(" \n \n", 1, "gh exited with code 1")]
    public void The_reason_of_a_silent_failure_names_the_exit_code(string text, int exitCode, string expected)
        => Assert.Equal(expected, GhCliReader.Reason(text, exitCode));

    [Fact]
    public void FirstLine_skips_blank_lines_and_trims()
        => Assert.Equal("a b", GhCliReader.FirstLine("\n \t\n  a b \nc"));

    [Fact]
    public void FirstLine_of_blank_text_is_null()
        => Assert.Null(GhCliReader.FirstLine("\n  \n"));
}
