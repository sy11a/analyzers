using System.Globalization;
using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0113, a new project that no solution lists (0010 R-066, spec C-12): when git is read, what a solution lists, the nesting
/// exemption, the finding and its fix, and the problems that end the run.
/// </summary>
public sealed class ProjectInSolutionRuleTests
{
    private const string Solution = "Sy11a.Analyzers.slnx";

    private const string NewProject = "src/New/New.csproj";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ChangedPath A(string path) => new(path, 'A');

    private static string Slnx(params string[] paths)
        => "<Solution>\n" + string.Concat(paths.Select(static path => "  <Project Path=\"" + path + "\" />\n")) + "</Solution>\n";

    private static Dictionary<string, string> HeadFiles(params (string Path, string Text)[] files)
        => files.ToDictionary(static file => "head:" + file.Path, static file => file.Text, StringComparer.Ordinal);

    private static FakeGitReader Git(params (string Path, string Text)[] solutions)
        => new() { HeadFiles = [.. solutions.Select(static solution => solution.Path)], Files = HeadFiles(solutions) };

    // The run over the changed paths, before the pull request is created.
    private static RunContext ContextOf(IReadOnlyList<ChangedPath> changed, IGitReader? git)
    {
        GitChange change = new("feature/x", "origin/master", "base", "head", [], changed, PullRequest: null);
        return PreCreateContext.For(change, git);
    }

    private static async Task AssertPassesAsync(string project, FakeGitReader git)
    {
        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A(project)], git), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    private static async Task<Finding> SingleFindingAsync(string project, FakeGitReader git, params ChangedPath[] more)
    {
        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([.. more, A(project)], git), Token);

        Assert.Null(outcome.Problem);
        return Assert.Single(outcome.Findings);
    }

    private static async Task<ToolProblem> ProblemAsync(FakeGitReader git)
    {
        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A(NewProject)], git), Token);

        Assert.Empty(outcome.Findings);
        return Assert.IsType<ToolProblem>(outcome.Problem);
    }

    [Fact]
    public void The_rule_is_SYG0113_and_needs_the_diff()
    {
        ProjectInSolutionRule rule = new();

        Assert.Equal("SYG0113", rule.Info.Id);
        Assert.Equal(RuleInputs.Diff, rule.Needs);
        Assert.Equal("new project not in the solution", rule.Info.Title);
        Assert.Contains("#726", rule.Info.Why, StringComparison.Ordinal);
        Assert.Equal("do not move the project under another project's directory to pass", rule.Info.Not);
    }

    [Fact]
    public async Task A_change_that_adds_no_project_reads_no_gitAsync()
    {
        FakeGitReader git = Git((Solution, Slnx()));

        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A("src/New/A.cs"), new ChangedPath("src/Old/Old.csproj", 'M')], git), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(git.Reads);
    }

    [Fact]
    public async Task Without_a_git_reader_the_rule_is_cleanAsync()
    {
        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A(NewProject)], git: null), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_head_without_a_solution_is_clean_and_reads_no_fileAsync()
    {
        FakeGitReader git = new() { HeadFiles = ["README.md", NewProject] };

        await AssertPassesAsync(NewProject, git);
        Assert.Equal(["list:head"], git.Reads);
    }

    [Fact]
    public async Task A_project_a_root_slnx_lists_passesAsync()
    {
        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A(NewProject)], Git((Solution, Slnx("src/New/New.csproj")))), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_project_a_nested_slnx_lists_through_dot_dot_passesAsync()
    {
        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A(NewProject)], Git(("tests/Suite/Suite.slnx", Slnx("../../src/New/New.csproj")))), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_project_an_sln_lists_with_backslashes_passesAsync()
    {
        const string Sln = "Microsoft Visual Studio Solution File, Format Version 12.00\r\n"
            + "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"New\", \"src\\New\\New.csproj\", \"{11111111-1111-1111-1111-111111111111}\"\r\n"
            + "EndProject\r\n";

        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A(NewProject)], Git(("App.sln", Sln))), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_project_inside_a_folder_element_of_a_slnx_passesAsync()
    {
        const string Text = "<Solution>\n  <Folder Name=\"/src/\">\n    <Project Path=\"src/New/New.csproj\" />\n  </Folder>\n</Solution>\n";

        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A(NewProject)], Git((Solution, Text))), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_project_listed_with_another_letter_case_passesAsync()
    {
        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A(NewProject)], Git((Solution, Slnx("SRC/new/NEW.csproj")))), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_project_listed_in_any_one_of_several_solutions_passesAsync()
    {
        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A(NewProject)], Git((Solution, Slnx("src/Other/Other.csproj")), ("fixtures/F.slnx", Slnx("../src/New/New.csproj")))), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task An_unlisted_project_is_one_safe_finding_with_the_dotnet_sln_fixAsync()
    {
        FakeGitReader git = Git((Solution, Slnx("src/Other/Other.csproj")));

        Finding finding = await SingleFindingAsync(NewProject, git);

        Assert.Equal("SYG0113", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal(NewProject, finding.Path);
        Assert.Equal(1, finding.StartLine);
        Assert.NotNull(finding.Details);
        Assert.Equal(NewProject, finding.Details.Subject);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.False(finding.Details.FixSharedRef);
        Assert.Equal(
            "dotnet sln 'Sy11a.Analyzers.slnx' add 'src/New/New.csproj' && git commit -m 'build: list New.csproj in Sy11a.Analyzers.slnx' -- 'Sy11a.Analyzers.slnx'",
            finding.Details.FixCommand);
        Assert.Equal(
            "src/New/New.csproj is a new project that no solution lists (Sy11a.Analyzers.slnx): add it to Sy11a.Analyzers.slnx",
            finding.Message);
        Assert.Equal(["list:head", "read:head:" + Solution], git.Reads);
    }

    [Fact]
    public async Task The_fix_commits_the_solution_alone_and_never_with_dash_aAsync()
    {
        string fix = (await SingleFindingAsync(NewProject, Git((Solution, Slnx())))).Details!.FixCommand!;

        Assert.EndsWith(" -- 'Sy11a.Analyzers.slnx'", fix, StringComparison.Ordinal);
        Assert.DoesNotContain("commit -a", fix, StringComparison.Ordinal);
        Assert.DoesNotContain("commit -am", fix, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_path_with_a_space_and_a_quote_is_quoted_in_the_fixAsync()
    {
        const string Project = "src/My App/it's.csproj";

        string fix = (await SingleFindingAsync(Project, Git(("My Sln.slnx", Slnx())))).Details!.FixCommand!;

        Assert.StartsWith("dotnet sln " + ShellQuote.Quote("My Sln.slnx") + " add " + ShellQuote.Quote(Project) + " && ", fix, StringComparison.Ordinal);
        Assert.Contains("git commit -m " + ShellQuote.Quote("build: list it's.csproj in My Sln.slnx"), fix, StringComparison.Ordinal);
        Assert.EndsWith(" -- " + ShellQuote.Quote("My Sln.slnx"), fix, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_fix_names_the_deepest_solution_that_holds_the_projectAsync()
    {
        const string Project = "src/Lib/New/New.csproj";
        FakeGitReader git = Git((Solution, Slnx()), ("src/Src.slnx", Slnx()), ("src/Lib/Lib.slnx", Slnx()), ("tests/T.slnx", Slnx()));

        Finding finding = await SingleFindingAsync(Project, git);

        Assert.StartsWith("dotnet sln 'src/Lib/Lib.slnx' add 'src/Lib/New/New.csproj' && ", finding.Details!.FixCommand, StringComparison.Ordinal);
        Assert.EndsWith(" -- 'src/Lib/Lib.slnx'", finding.Details.FixCommand, StringComparison.Ordinal);
        Assert.Contains("(Sy11a.Analyzers.slnx and 3 more): add it to src/Lib/Lib.slnx", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unlisted_project_under_a_listed_project_directory_passes_as_a_fixtureAsync()
    {
        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A("tests/X.Tests/fixtures/Y/Y.csproj")], Git((Solution, Slnx("tests/X.Tests/X.Tests.csproj")))), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_fixture_under_a_listed_project_directory_of_another_letter_case_passesAsync()
    {
        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A("Tests/X.Tests/fixtures/Y/Y.csproj")], Git((Solution, Slnx("tests/X.Tests/X.Tests.csproj")))), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_sibling_directory_that_shares_a_prefix_is_not_nestedAsync()
    {
        Finding finding = await SingleFindingAsync("tests/X.TestsMore/M/M.csproj", Git((Solution, Slnx("tests/X.Tests/X.Tests.csproj"))));

        Assert.Equal("tests/X.TestsMore/M/M.csproj", finding.Path);
    }

    [Fact]
    public async Task A_listed_project_at_the_repository_root_exempts_nothingAsync()
    {
        Finding finding = await SingleFindingAsync(NewProject, Git((Solution, Slnx("App.csproj"))));

        Assert.Equal(NewProject, finding.Path);
    }

    [Fact]
    public async Task A_moved_project_the_solution_still_names_at_its_old_path_firesAsync()
    {
        FakeGitReader git = Git((Solution, Slnx("src/Old/Old.csproj")));

        Finding finding = await SingleFindingAsync(NewProject, git, new ChangedPath("src/Old/Old.csproj", 'D'));

        Assert.Equal(NewProject, finding.Path);
    }

    [Fact]
    public async Task Each_unlisted_project_is_its_own_finding_in_diff_orderAsync()
    {
        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf(
            [A("src/B/B.csproj"), A("src/Listed/Listed.csproj"), A("src/A/A.CSPROJ")],
            Git((Solution, Slnx("src/Listed/Listed.csproj")))), Token);

        Assert.Equal<string>(["src/B/B.csproj", "src/A/A.CSPROJ"], outcome.Findings.Select(static finding => finding.Path), StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_listed_path_that_leaves_the_repository_root_lists_nothingAsync()
    {
        Finding finding = await SingleFindingAsync("New/New.csproj", Git((Solution, Slnx("../New/New.csproj"))));

        Assert.Equal("New/New.csproj", finding.Path);
    }

    [Fact]
    public async Task A_solution_git_has_no_text_for_is_skippedAsync()
    {
        FakeGitReader git = new() { HeadFiles = [Solution, "Other.slnx"], Files = HeadFiles(("Other.slnx", Slnx("src/New/New.csproj"))) };

        await AssertPassesAsync(NewProject, git);
        Assert.Equal(["list:head", "read:head:" + Solution, "read:head:Other.slnx"], git.Reads);
    }

    [Fact]
    public async Task A_git_that_cannot_list_the_tree_is_SYG_GITAsync()
    {
        ToolProblem problem = await ProblemAsync(new FakeGitReader { ListFailsWith = "bad tree" });

        Assert.Equal(GitChangeLoader.GitProblemId, problem.Id);
        Assert.Equal("SYG0113 could not read the repository: bad tree", problem.Message);
    }

    [Fact]
    public async Task A_git_that_cannot_read_a_solution_is_SYG_GITAsync()
    {
        ToolProblem problem = await ProblemAsync(new FakeGitReader { HeadFiles = [Solution], ReadFailsWith = "bad blob" });

        Assert.Equal(GitChangeLoader.GitProblemId, problem.Id);
        Assert.Equal("SYG0113 could not read the repository: bad blob", problem.Message);
    }

    [Fact]
    public async Task A_malformed_slnx_is_the_SYG_SOLUTION_problemAsync()
    {
        ToolProblem problem = await ProblemAsync(Git((Solution, "<Solution><Project Path=\"a.csproj\">")));

        Assert.Equal("SYG-SOLUTION", problem.Id);
        Assert.StartsWith("SYG0113 could not read Sy11a.Analyzers.slnx: the solution does not parse: ", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_external_entity_in_a_slnx_is_refused_and_never_expandedAsync()
    {
        const string Xxe = "<?xml version=\"1.0\"?>\n<!DOCTYPE Solution [<!ENTITY x SYSTEM \"file:///etc/passwd\">]>\n"
            + "<Solution>\n  <Project Path=\"src/New/New.csproj\">&x;</Project>\n</Solution>\n";
        FakeGitReader git = Git((Solution, Xxe));

        RuleOutcome outcome = await new ProjectInSolutionRule().CheckAsync(ContextOf([A(NewProject)], git), Token);

        Assert.Empty(outcome.Findings);
        ToolProblem problem = Assert.IsType<ToolProblem>(outcome.Problem);
        Assert.Equal("SYG-SOLUTION", problem.Id);
        Assert.Contains("DTD is prohibited", problem.Message, StringComparison.Ordinal);
        Assert.Equal(["list:head", "read:head:" + Solution], git.Reads);
    }

    // The entity l{level} of a billion-laughs payload: ten references to the entity one level down.
    private static string LaughEntity(int level)
    {
        string below = string.Create(CultureInfo.InvariantCulture, $"&l{level - 1};");
        return string.Create(CultureInfo.InvariantCulture, $"<!ENTITY l{level} \"{string.Concat(Enumerable.Repeat(below, 10))}\">");
    }

    [Fact]
    public async Task A_billion_laughs_payload_in_a_slnx_is_refusedAsync()
    {
        string entities = string.Concat(Enumerable.Range(1, 9).Select(static level => LaughEntity(level)));
        string payload = "<?xml version=\"1.0\"?>\n<!DOCTYPE Solution [<!ENTITY l0 \"lol\">" + entities + "]>\n"
            + "<Solution>\n  <Project Path=\"src/New/New.csproj\">&l9;</Project>\n</Solution>\n";

        ToolProblem problem = await ProblemAsync(Git((Solution, payload)));

        Assert.Equal("SYG-SOLUTION", problem.Id);
        Assert.Contains("DTD is prohibited", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_solution_larger_than_the_cap_is_the_SYG_SOLUTION_problemAsync()
    {
        string text = Slnx() + new string(' ', (4 * 1024 * 1024) + 1 - Slnx().Length);

        ToolProblem problem = await ProblemAsync(Git((Solution, text)));

        Assert.Equal("SYG-SOLUTION", problem.Id);
        Assert.Equal("SYG0113 could not read Sy11a.Analyzers.slnx: the solution is larger than 4194304 characters", problem.Message);
    }
}
