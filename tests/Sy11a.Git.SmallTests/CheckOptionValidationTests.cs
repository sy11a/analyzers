using Sy11a.Gate;
using Sy11a.Git.Cli;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The command line combinations <c>check</c> cannot serve (0010 R-001, R-011): each one is a <c>SYG-USAGE</c> problem with its own text.
/// The body file that does not exist needs the file system and is covered in the large tier.
/// </summary>
public sealed class CheckOptionValidationTests
{
    [Fact]
    public void The_usage_problem_id_is_SYG_USAGE()
        => Assert.Equal("SYG-USAGE", CheckOptionValidation.UsageProblemId);

    [Fact]
    public void Validate_with_no_options_succeeds_with_the_default_point_and_no_pull_request()
    {
        ToolProblem? problem = CheckOptionValidation.Validate(pullRequestText: null, title: null, bodyFile: null, pointText: null, baseRef: null, head: "HEAD", branch: null, out int? pullRequest, out GatePoint point);

        Assert.Null(problem);
        Assert.Null(pullRequest);
        Assert.Equal(GatePoint.LocalCi, point);
    }

    [Fact]
    public void Validate_with_every_valid_option_gives_the_number_and_the_point()
    {
        ToolProblem? problem = CheckOptionValidation.Validate("42", title: null, bodyFile: null, "merge", "origin/master", "HEAD", "feature/x", out int? pullRequest, out GatePoint point);

        Assert.Null(problem);
        Assert.Equal(42, pullRequest);
        Assert.Equal(GatePoint.Merge, point);
    }

    [Fact]
    public void Validate_reports_the_pull_request_exclusion_first()
    {
        ToolProblem? problem = CheckOptionValidation.Validate("7", "feat: x", bodyFile: null, "whenever", "-x", "HEAD", branch: null, out int? pullRequest, out _);

        Assert.NotNull(problem);
        Assert.Contains("--pr cannot be combined", problem.Message, StringComparison.Ordinal);
        Assert.Null(pullRequest);
    }

    [Fact]
    public void Validate_reports_the_point_before_the_refs()
    {
        ToolProblem? problem = CheckOptionValidation.Validate(pullRequestText: null, title: null, bodyFile: null, "whenever", "-x", "HEAD", branch: null, out _, out _);

        Assert.NotNull(problem);
        Assert.Contains("--point must be", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_reports_the_refs_before_the_pull_request_number()
    {
        ToolProblem? problem = CheckOptionValidation.Validate("abc", title: null, bodyFile: null, pointText: null, "-x", "HEAD", branch: null, out int? pullRequest, out _);

        Assert.NotNull(problem);
        Assert.Contains("--base must name a ref", problem.Message, StringComparison.Ordinal);
        Assert.Null(pullRequest);
    }

    [Fact]
    public void Validate_reports_a_pull_request_that_is_not_a_number_last()
    {
        ToolProblem? problem = CheckOptionValidation.Validate("abc", title: null, bodyFile: null, pointText: null, baseRef: null, "HEAD", branch: null, out int? pullRequest, out _);

        Assert.NotNull(problem);
        Assert.Contains("--pr must be a positive number", problem.Message, StringComparison.Ordinal);
        Assert.Null(pullRequest);
    }

    [Theory]
    [InlineData("feat: x", null)]
    [InlineData(null, "body.md")]
    [InlineData("feat: x", "body.md")]
    public void ValidatePullRequestExclusion_with_a_pull_request_and_planned_text_is_a_usage_problem(string? title, string? bodyFile)
    {
        ToolProblem? problem = CheckOptionValidation.ValidatePullRequestExclusion("7", title, bodyFile);

        Assert.NotNull(problem);
        Assert.Equal("SYG-USAGE", problem.Id);
        Assert.Equal(
            "--pr cannot be combined with --title or --body-file: the pull request's own text is read with gh",
            problem.Message);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("7", null, null)]
    [InlineData(null, "feat: x", null)]
    [InlineData(null, null, "body.md")]
    [InlineData(null, "feat: x", "body.md")]
    public void ValidatePullRequestExclusion_without_both_sides_succeeds(string? pullRequest, string? title, string? bodyFile)
        => Assert.Null(CheckOptionValidation.ValidatePullRequestExclusion(pullRequest, title, bodyFile));

    [Fact]
    public void ValidatePoint_without_a_text_gives_the_default_point()
    {
        ToolProblem? problem = CheckOptionValidation.ValidatePoint(pointText: null, out GatePoint point);

        Assert.Null(problem);
        Assert.Equal(GatePoint.LocalCi, point);
    }

    [Theory]
    [InlineData("pre-push", "PrePush")]
    [InlineData("pre-create", "PreCreate")]
    [InlineData("local-ci", "LocalCi")]
    [InlineData("merge", "Merge")]
    public void ValidatePoint_with_a_known_text_gives_its_point(string text, string expected)
    {
        ToolProblem? problem = CheckOptionValidation.ValidatePoint(text, out GatePoint point);

        Assert.Null(problem);
        Assert.Equal(Enum.Parse<GatePoint>(expected), point);
    }

    [Fact]
    public void ValidatePoint_with_an_unknown_text_names_it_and_keeps_the_default_point()
    {
        ToolProblem? problem = CheckOptionValidation.ValidatePoint("whenever", out GatePoint point);

        Assert.NotNull(problem);
        Assert.Equal("SYG-USAGE", problem.Id);
        Assert.Equal("--point must be pre-push, pre-create, local-ci or merge; got 'whenever'", problem.Message);
        Assert.Equal(GatePoint.LocalCi, point);
    }

    [Fact]
    public void ValidateRefs_with_no_refs_succeeds()
        => Assert.Null(CheckOptionValidation.ValidateRefs(baseRef: null, head: null, branch: null));

    [Fact]
    public void ValidateRefs_with_three_good_refs_succeeds()
        => Assert.Null(CheckOptionValidation.ValidateRefs("origin/master", "HEAD", "feature/x"));

    [Fact]
    public void ValidateRefs_names_the_base_first()
    {
        ToolProblem? problem = CheckOptionValidation.ValidateRefs("-a", "-b", "-c");

        Assert.NotNull(problem);
        Assert.Equal("--base must name a ref; got '-a'", problem.Message);
    }

    [Fact]
    public void ValidateRefs_names_the_head_when_the_base_is_good()
    {
        ToolProblem? problem = CheckOptionValidation.ValidateRefs("origin/master", "-b", "-c");

        Assert.NotNull(problem);
        Assert.Equal("--head must name a ref; got '-b'", problem.Message);
    }

    [Fact]
    public void ValidateRefs_names_the_branch_when_base_and_head_are_good()
    {
        ToolProblem? problem = CheckOptionValidation.ValidateRefs("origin/master", "HEAD", string.Empty);

        Assert.NotNull(problem);
        Assert.Equal("--branch must name a ref; got ''", problem.Message);
    }

    [Fact]
    public void ValidateRef_without_a_value_succeeds()
        => Assert.Null(CheckOptionValidation.ValidateRef("--base", value: null));

    [Theory]
    [InlineData("master")]
    [InlineData("origin/master")]
    [InlineData("a-b")]
    [InlineData("x")]
    public void ValidateRef_with_a_name_succeeds(string value)
        => Assert.Null(CheckOptionValidation.ValidateRef("--base", value));

    [Theory]
    [InlineData("")]
    [InlineData("-x")]
    [InlineData("--upload-pack=evil")]
    [InlineData("-")]
    public void ValidateRef_with_an_empty_or_dash_value_is_a_usage_problem(string value)
    {
        ToolProblem? problem = CheckOptionValidation.ValidateRef("--head", value);

        Assert.NotNull(problem);
        Assert.Equal("SYG-USAGE", problem.Id);
        Assert.Equal($"--head must name a ref; got '{value}'", problem.Message);
    }

    [Fact]
    public void ValidateBodyFile_without_a_file_succeeds()
        => Assert.Null(CheckOptionValidation.ValidateBodyFile(bodyFile: null));

    [Fact]
    public void ValidatePullRequestNumber_without_a_text_succeeds_with_no_number()
    {
        ToolProblem? problem = CheckOptionValidation.ValidatePullRequestNumber(pullRequestText: null, out int? pullRequest);

        Assert.Null(problem);
        Assert.Null(pullRequest);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("7", 7)]
    [InlineData("0042", 42)]
    [InlineData("2147483647", int.MaxValue)]
    public void ValidatePullRequestNumber_with_a_positive_number_gives_it(string text, int expected)
    {
        ToolProblem? problem = CheckOptionValidation.ValidatePullRequestNumber(text, out int? pullRequest);

        Assert.Null(problem);
        Assert.Equal(expected, pullRequest);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("+3")]
    [InlineData("")]
    [InlineData(" 3")]
    [InlineData("1.5")]
    [InlineData("2147483648")]
    public void ValidatePullRequestNumber_with_anything_else_is_a_usage_problem(string text)
    {
        ToolProblem? problem = CheckOptionValidation.ValidatePullRequestNumber(text, out int? pullRequest);

        Assert.NotNull(problem);
        Assert.Equal("SYG-USAGE", problem.Id);
        Assert.Equal($"--pr must be a positive number; got '{text}'", problem.Message);
        Assert.Null(pullRequest);
    }
}
