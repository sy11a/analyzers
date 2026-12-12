using System.Globalization;
using Sy11a.Deps.Cli;
using Sy11a.Deps.Inputs;
using Sy11a.Deps.Rules;
using Sy11a.Gate;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The map between the head projects and the report (0011 R-062): the declared frameworks become the rules' inputs, the verdict
/// becomes error findings, advisory signals and not-checked lines, and every excluded path is one not-checked line so that
/// the setting never silences a project quietly (plan ruling "Excluded projects"). The excluded group is capped twice over:
/// the head read caps the list itself and carries a flag of what it withheld (review 967 M1), and the report caps the lines
/// it lists — the closing line is a flag like the problem log's and names no count.
/// </summary>
public sealed class TfmPlatformTests
{
    private static HeadProject Project(string path, params DeclaredFramework[] frameworks)
        => new(path, ProjectFrameworksResult.Declared(frameworks));

    [Fact]
    public void The_inputs_are_every_framework_of_every_project_in_order_with_its_file_and_line()
    {
        IReadOnlyList<TfmInput> inputs = TfmPlatform.InputsOf(
        [
            Project("a/a.csproj", new DeclaredFramework("net10.0", "a/a.csproj", 3), new DeclaredFramework("net9.0", "a/a.csproj", 3)),
            Project("b/b.csproj", new DeclaredFramework("net8.0", "Directory.Build.props", 5)),
        ]);

        Assert.Equal(
            [
                new TfmInput("a/a.csproj", "net10.0", "a/a.csproj", 3),
                new TfmInput("a/a.csproj", "net9.0", "a/a.csproj", 3),
                new TfmInput("b/b.csproj", "net8.0", "Directory.Build.props", 5),
            ],
            inputs);
    }

    [Fact]
    public void No_projects_are_no_inputs() =>
        Assert.Empty(TfmPlatform.InputsOf([]));

    [Fact]
    public void Only_the_error_findings_are_report_findings_with_level_error_and_the_place_of_the_value()
    {
        TfmVerdict verdict = new(
            [
                new TfmFinding("SYV0022", IsError: true, "src/a.csproj", 7, "src/a.csproj targets net8.0: channel 8.0 reached end of support on 2026-11-10"),
                new TfmFinding("SYV0022", IsError: false, "src/b.csproj", 3, "advisory"),
            ],
            []);

        Finding finding = Assert.Single(TfmPlatform.FindingsOf(verdict));

        Assert.Equal("SYV0022", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal("src/a.csproj targets net8.0: channel 8.0 reached end of support on 2026-11-10", finding.Message);
        Assert.Equal("src/a.csproj", finding.Path);
        Assert.Equal(7, finding.StartLine);
        Assert.Equal(1, finding.StartColumn);
        Assert.Null(finding.Details?.PathBaseId);
    }

    [Fact]
    public void Only_the_advisory_findings_are_signals_of_kind_SYV0022_at_the_place_of_the_value()
    {
        TfmVerdict verdict = new(
            [
                new TfmFinding("SYV0022", IsError: true, "src/a.csproj", 7, "error"),
                new TfmFinding("SYV0022", IsError: false, "src/b.csproj", 3, "b reaches end of support, 16 days left"),
            ],
            []);

        AdvisorySignal signal = Assert.Single(TfmPlatform.SignalsOf(verdict));

        Assert.Equal(new AdvisorySignal("SYV0022", "src/b.csproj", 3, "b reaches end of support, 16 days left", Detail: null), signal);
    }

    [Fact]
    public void The_not_checked_lines_come_first_then_one_line_per_excluded_path()
    {
        TfmVerdict verdict = new([], ["a.csproj: net8.0: channel 8.0 is not in the mirror's release index (x)"]);

        IReadOnlyList<NotCheckedRule> lines = TfmPlatform.NotCheckedOf(verdict, ["tests/x/fixtures/old.csproj", "tests/y/fixtures/older.csproj"], excludedWithheld: false, []);

        Assert.Equal(
            [
                new NotCheckedRule("SYV0022", "a.csproj: net8.0: channel 8.0 is not in the mirror's release index (x)"),
                new NotCheckedRule("SYV0022", "tests/x/fixtures/old.csproj: excluded by deps.tfm.excludeProjects"),
                new NotCheckedRule("SYV0022", "tests/y/fixtures/older.csproj: excluded by deps.tfm.excludeProjects"),
            ],
            lines);
    }

    [Fact]
    public void Nothing_unchecked_and_nothing_excluded_is_no_lines() =>
        Assert.Empty(TfmPlatform.NotCheckedOf(new TfmVerdict([], []), [], excludedWithheld: false, []));

    [Fact]
    public void The_excluded_paths_are_capped_at_a_hundred_lines_and_one_closing_line()
    {
        List<string> excluded = [.. Enumerable.Range(0, 101).Select(index => string.Create(CultureInfo.InvariantCulture, $"src/p{index:D3}/p.csproj"))];

        IReadOnlyList<NotCheckedRule> lines = TfmPlatform.NotCheckedOf(new TfmVerdict([], []), excluded, excludedWithheld: false, []);

        Assert.Equal(101, lines.Count);
        Assert.Equal("src/p000/p.csproj: excluded by deps.tfm.excludeProjects", lines[0].Reason);
        Assert.Equal("src/p099/p.csproj: excluded by deps.tfm.excludeProjects", lines[99].Reason);
        Assert.Equal("and more excluded paths not listed", lines[100].Reason);
        Assert.DoesNotContain(lines[100].Reason, c => char.IsDigit(c));
    }

    [Fact]
    public void The_closing_line_of_a_full_excluded_list_is_a_flag_and_names_no_count()
    {
        // The head read stored ten thousand paths and withheld more: the report lists a hundred of them and the closing
        // line is a flag, like the problem log's — it says that more were withheld, not how many, so no number a reader
        // could check is promised.
        List<string> excluded = [.. Enumerable.Range(0, 10_000).Select(index => string.Create(CultureInfo.InvariantCulture, $"src/p{index:D5}/p.csproj"))];

        IReadOnlyList<NotCheckedRule> lines = TfmPlatform.NotCheckedOf(new TfmVerdict([], []), excluded, excludedWithheld: true, []);

        Assert.Equal(101, lines.Count);
        Assert.Equal("src/p00000/p.csproj: excluded by deps.tfm.excludeProjects", lines[0].Reason);
        Assert.Equal("src/p00099/p.csproj: excluded by deps.tfm.excludeProjects", lines[99].Reason);
        Assert.Equal("and more excluded paths not listed", lines[100].Reason);
        Assert.DoesNotContain(lines[100].Reason, c => char.IsDigit(c));
    }

    [Fact]
    public void The_paths_the_walk_withheld_are_flagged_though_none_is_listed()
    {
        IReadOnlyList<NotCheckedRule> lines = TfmPlatform.NotCheckedOf(new TfmVerdict([], []), [], excludedWithheld: true, []);

        NotCheckedRule line = Assert.Single(lines);
        Assert.Equal("and more excluded paths not listed", line.Reason);
        Assert.DoesNotContain(line.Reason, c => char.IsDigit(c));
    }

    [Fact]
    public void The_submodules_keep_their_own_group_and_their_own_closing_line()
    {
        IReadOnlyList<NotCheckedRule> lines = TfmPlatform.NotCheckedOf(new TfmVerdict([], []), ["a/a.csproj"], excludedWithheld: false, ["sub/s"]);

        Assert.Equal(
            [
                new NotCheckedRule("SYV0022", "a/a.csproj: excluded by deps.tfm.excludeProjects"),
                new NotCheckedRule("SYV0022", "sub/s: a submodule; its projects are not checked"),
            ],
            lines);
    }

    [Fact]
    public void The_closing_line_of_the_submodules_names_the_group_and_names_no_count()
    {
        // The group's own label is "submodules": each line already says the projects are not checked, and the shared
        // closing line would else read "and more submodules not checked not listed".
        List<string> submodules = [.. Enumerable.Range(0, 101).Select(index => string.Create(CultureInfo.InvariantCulture, $"sub/s{index:D3}"))];

        IReadOnlyList<NotCheckedRule> lines = TfmPlatform.NotCheckedOf(new TfmVerdict([], []), [], excludedWithheld: false, submodules);

        Assert.Equal(101, lines.Count);
        Assert.Equal("sub/s000: a submodule; its projects are not checked", lines[0].Reason);
        Assert.Equal("and more submodules not listed", lines[100].Reason);
        Assert.DoesNotContain(lines[100].Reason, c => char.IsDigit(c));
    }
}
