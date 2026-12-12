using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GeneratedOutputRuleSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// What SYG0114, SYG0115 and SYG0116 have in common (0010 R-068 to R-070, R-011, C-13): their catalog entries, when each
/// reads git, the shape of their findings, and a git that cannot answer ending the run as <c>SYG-GIT</c>, never clean.
/// </summary>
public sealed class GeneratedOutputRulesTests
{
    // A head every rule of the set fires on when it runs: a project no line ignores, a tracked bin, editor settings that
    // hide nothing.
    private const string Tracked = "src/App/App.csproj,src/App/bin/App.dll";

    private const string Blobs = ".gitignore=*.log\n|.vscode/settings.json={}";

    [Theory]
    [InlineData("SYG0114", "generated output not ignored", "add the line the finding names to the .gitignore in the same pull request", "do not rely on core.excludesFile or .git/info/exclude: a clone does not have them")]
    [InlineData("SYG0115", "generated output tracked", "untrack the directory with git rm -r --cached in a new commit and ignore it in .gitignore", "do not delete the files from disk, and do not rename the directory to dodge the set")]
    [InlineData("SYG0116", "editor shows generated output", "map a glob for each generated directory to true in files.exclude and search.exclude", "do not exclude the whole source tree to pass")]
    public void Each_rule_has_its_id_title_and_catalog_text_and_needs_the_diff(string ruleId, string title, string doText, string notText)
    {
        IGitRule rule = RuleOf(ruleId);

        Assert.Equal((ruleId, title, doText, notText), (rule.Info.Id, rule.Info.Title, rule.Info.Do, rule.Info.Not));
        Assert.Equal(RuleInputs.Diff, rule.Needs);
        Assert.False(string.IsNullOrWhiteSpace(rule.Info.Why));
        Assert.Contains(rule.Info.Id, RuleInfoTable.Infos.Select(static info => info.Id), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("SYG0114", "README.md", false)]
    [InlineData("SYG0114", "src/App/Program.cs", false)]
    [InlineData("SYG0114", ".vscode/settings.json", false)]
    [InlineData("SYG0114", ".gitignore", true)]
    [InlineData("SYG0114", "src/App/App.csproj", true)]
    [InlineData("SYG0114", "web/package.json", true)]
    [InlineData("SYG0114", "sy11a-analyzers.json", true)]
    [InlineData("SYG0115", "README.md", true)]
    [InlineData("SYG0115", "", true)]
    [InlineData("SYG0116", "README.md", false)]
    [InlineData("SYG0116", "sy11a-analyzers.json", false)]
    [InlineData("SYG0116", ".vscode/launch.json", false)]
    [InlineData("SYG0116", ".vscode/settings.json", true)]
    [InlineData("SYG0116", ".gitignore", true)]
    [InlineData("SYG0116", "src/App/App.csproj", true)]
    [InlineData("SYG0116", "web/package.json", true)]
    public async Task A_rule_reads_git_only_on_a_range_that_touches_its_inputsAsync(string ruleId, string changed, bool fires)
    {
        FakeGitReader git = Head(Tracked, Blobs);

        IReadOnlyList<Finding> findings = await FindingsAsync(ruleId, git, changed);

        Assert.Equal(fires, findings.Count > 0);
        Assert.Equal(fires, git.Reads.Contains("list:head"));
        Assert.True(fires || git.Reads.Count is 0, "an untouched range read git: " + string.Join(", ", git.Reads));
    }

    [Theory]
    [InlineData("SYG0114", "error", ".gitignore", true)]
    [InlineData("SYG0115", "error", "src/App/bin/App.dll", true)]
    [InlineData("SYG0116", "warning", ".vscode/settings.json", false)]
    public async Task A_finding_sits_on_line_1_of_its_file_with_the_directory_as_subject_and_a_safe_fixAsync(string ruleId, string level, string path, bool hasFix)
    {
        Finding finding = (await FindingsAsync(ruleId, Head(Tracked, Blobs), ".gitignore"))[0];

        Assert.Equal((ruleId, level, path, 1), (finding.RuleId, finding.Level, finding.Path, finding.StartLine));
        Assert.NotNull(finding.Details);
        Assert.Equal("src/App/bin/", finding.Details.Subject);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.Equal(hasFix, finding.Details.FixCommand is not null);
        Assert.NotEqual(true, finding.Details.FixSharedRef);
    }

    [Theory]
    [InlineData("SYG0114")]
    [InlineData("SYG0115")]
    [InlineData("SYG0116")]
    public async Task Without_a_git_reader_a_rule_is_cleanAsync(string ruleId)
    {
        RuleOutcome outcome = await RunAsync(ruleId, git: null, ".gitignore");

        Assert.Equal((0, 0, null), (outcome.Findings.Count, outcome.Advisory.Count, outcome.Problem));
    }

    [Theory]
    [InlineData("SYG0114", true, "bad tree")]
    [InlineData("SYG0115", true, "bad tree")]
    [InlineData("SYG0116", true, "bad tree")]
    [InlineData("SYG0114", false, "bad blob")]
    [InlineData("SYG0116", false, "bad blob")]
    public async Task A_git_that_cannot_answer_is_SYG_GIT_and_never_cleanAsync(string ruleId, bool listFails, string failure)
    {
        FakeGitReader git = listFails
            ? new FakeGitReader { ListFailsWith = failure }
            : new FakeGitReader { HeadFiles = [.. Split(Tracked, ','), ".gitignore", ".vscode/settings.json"], ReadFailsWith = failure };

        ToolProblem problem = await ProblemAsync(ruleId, git, ".gitignore");

        Assert.Equal(GitChangeLoader.GitProblemId, problem.Id);
        Assert.Equal(ruleId + " could not read the repository: " + failure, problem.Message);
    }
}
