using System.Globalization;
using System.Text;
using static Sy11a.Deps.Tests.CheckHarness;

namespace Sy11a.Deps.Tests;

/// <summary>
/// <c>check</c> end to end for SYV0022 and SYV-TFM (0011 R-061, R-062) in this process: the head's projects read from git
/// objects of a real repository, the fixture mirror, a fixed clock and a platform at the latest patch of 10.0. The fixture
/// index lists 10.0 (end of support 2028-11-14) and 9.0 (2026-11-10) only. The settings are those of the head commit.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class CheckTfmInProcessTests
{
    private const string SettingsFileName = "sy11a-analyzers.json";

    private static readonly DateTimeOffset _afterNine = new(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Tf(string frameworks, string name = "TargetFramework")
        => $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <{name}>{frameworks}</{name}>\n  </PropertyGroup>\n</Project>\n";

    private static string Settings(params string[] globs)
        => "{\"schemaVersion\":1,\"deps\":{\"tfm\":{\"excludeProjects\":[" + string.Join(',', globs.Select(g => "\"" + g + "\"")) + "]}}}";

    // ---- SYV0022

    [Fact]
    public async Task A_supported_framework_exits_0_with_no_result_and_names_no_ruleAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("src/a/a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(run.Error);
        CheckSarif sarif = Sarif(repository);
        Assert.Empty(sarif.Results);
        Assert.Empty(sarif.NotChecked);
        SarifAdvisory advisory = Assert.Single(sarif.Advisory);
        Assert.Equal("host-root", advisory.Kind);
        Assert.Empty(SarifDocument.Read(repository.DefaultSarif).RuleIds);
        Assert.Contains("sarif: " + repository.DefaultSarif, run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_framework_past_its_end_of_support_is_an_SYV0022_error_at_the_value_and_exits_1Async()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("src/a/a.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifResult result = Assert.Single(Sarif(repository).Results);
        Assert.Equal("SYV0022", result.RuleId);
        Assert.Equal("error", result.Level);
        Assert.Equal("src/a/a.csproj targets net9.0: channel 9.0 reached end of support on 2026-11-10", result.Message);
        Assert.Equal("src/a/a.csproj", result.Uri);
        Assert.Equal(3, result.Line);
        Assert.Equal(["SYV0022"], SarifDocument.Read(repository.DefaultSarif).RuleIds);
    }

    [Fact]
    public async Task On_the_end_of_support_date_itself_the_framework_is_already_pastAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.Zero)), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.EndsWith("reached end of support on 2026-11-10", Assert.Single(Sarif(repository).Results).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_framework_within_90_days_of_its_end_is_an_advisory_with_the_days_left_and_exits_0Async()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("src/a/a.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        CheckSarif sarif = Sarif(repository);
        Assert.Empty(sarif.Results);
        SarifAdvisory signal = Assert.Single(sarif.Advisory, a => string.Equals(a.Kind, "SYV0022", StringComparison.Ordinal));
        Assert.Equal("SYV0022", signal.Kind);
        Assert.Equal("src/a/a.csproj", signal.Path);
        Assert.Equal(3, signal.Line);
        Assert.Equal("src/a/a.csproj targets net9.0: channel 9.0 reaches end of support on 2026-11-10, 16 days left", signal.Message);
    }

    [Fact]
    public async Task A_channel_the_release_index_does_not_list_is_a_not_checked_line_and_not_a_mirror_problemAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("src/a/a.csproj", Tf("net8.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(run.Error);
        CheckSarif sarif = Sarif(repository);
        Assert.Empty(sarif.Results);
        SarifNotChecked line = Assert.Single(sarif.NotChecked);
        Assert.Equal("SYV0022", line.RuleId);
        Assert.Equal(
            "src/a/a.csproj: net8.0: channel 8.0 is not in the mirror's release index (the mirror may be older than the framework)",
            line.Reason);
        Assert.DoesNotContain("SYV-MIRROR", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_multi_targeted_project_has_a_finding_per_dated_channel_and_a_line_per_unlisted_oneAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net10.0;net9.0;net8.0-windows", "TargetFrameworks")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        CheckSarif sarif = Sarif(repository);
        Assert.Equal("a.csproj targets net9.0: channel 9.0 reached end of support on 2026-11-10", Assert.Single(sarif.Results).Message);
        Assert.StartsWith("a.csproj: net8.0-windows: channel 8.0 is not in", Assert.Single(sarif.NotChecked).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_illegal_moniker_exits_2_with_SYV_TFM_naming_the_project_and_the_placeAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("foo1.0;netstandard2.0;net48", "TargetFrameworks")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: a.csproj: 'foo1.0' at a.csproj:3 is not a legal target framework moniker"],
            ErrorLines(run));
    }

    [Fact]
    public async Task The_worlds_without_a_channel_are_silent_and_a_net_11_is_illegalAsync()
    {
        using TempRepository silent = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("netstandard2.0;net48;net481", "TargetFrameworks")));
        using TempRepository illegal = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net11")));

        DepsRun quiet = await InProcessDeps.RunAsync(FullCheck(silent), Token);
        DepsRun refused = await InProcessDeps.RunAsync(FullCheck(illegal), Token);

        Assert.True(quiet.ExitCode is 0, quiet.Describe());
        Assert.Empty(Sarif(silent).NotChecked);
        Assert.True(refused.ExitCode is 2, refused.Describe());
        Assert.Contains("'net11' at a.csproj:3 is not a legal target framework moniker", refused.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_finding_from_the_props_points_at_the_props_fileAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Tf("net9.0")),
            ("src/a/a.csproj", "<Project><PropertyGroup/></Project>"));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        SarifResult result = Assert.Single(Sarif(repository).Results);
        Assert.Equal("Directory.Build.props", result.Uri);
        Assert.Equal(3, result.Line);
        Assert.StartsWith("src/a/a.csproj targets net9.0:", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_that_gets_its_framework_through_the_chain_is_checked_and_points_at_the_chain_fileAsync()
    {
        const string chain = "<Project>\n<Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" />\n</Project>";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Tf("net9.0")),
            ("src/Lambda/Directory.Build.props", chain),
            ("src/Lambda/Lambda.csproj", "<Project><PropertyGroup/></Project>"));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Empty(ErrorLines(run));
        CheckSarif sarif = Sarif(repository);
        SarifResult result = Assert.Single(sarif.Results);
        Assert.Equal("SYV0022", result.RuleId);
        Assert.Equal("error", result.Level);
        Assert.Equal("src/Lambda/Lambda.csproj targets net9.0: channel 9.0 reached end of support on 2026-11-10", result.Message);
        Assert.Equal("Directory.Build.props", result.Uri);
        Assert.Equal(3, result.Line);
        Assert.Empty(sarif.NotChecked);
        SarifAdvisory advisory = Assert.Single(sarif.Advisory);
        Assert.Equal("host-root", advisory.Kind);
        Assert.Empty(SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    [Fact]
    public async Task A_chain_no_directory_above_carries_exits_2_with_SYV_TFM_naming_the_project_and_the_importAsync()
    {
        const string chain = "<Project>\n<Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" />\n</Project>";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", chain),
            ("a.csproj", "<Project><PropertyGroup/></Project>"));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: a.csproj: the Import at Directory.Build.props:2 chains to Directory.Build.props, which no directory above carries"],
            ErrorLines(run));
        Assert.Equal(["SYV-TFM"], SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    [Fact]
    public async Task Affected_mode_reads_every_project_of_the_head_too_Async()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(Seeded(repository, _afterNine, PlatformFixtures.AtLatest(), "check", "--affected"), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        _ = Assert.Single(Sarif(repository).Results);
    }

    [Fact]
    public async Task The_head_option_reads_that_commit_and_not_the_work_tree_or_HEADAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net9.0")));
        string old = await RepositoryFiles.HeadAsync(repository, Token);
        RepositoryFiles.Write(repository, "a.csproj", Tf("net10.0"));
        await RepositoryFiles.CommitAsync(repository, "move to 10.0", Token);

        DepsRun atOld = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine, "--head", old), Token);
        DepsRun atHead = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(atOld.ExitCode is 1, atOld.Describe());
        Assert.True(atHead.ExitCode is 0, atHead.Describe());
    }

    [Fact]
    public async Task A_head_that_names_no_commit_exits_2_with_SYV_TFM_and_gits_wordsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository, "--head", "no-such-revision"), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        string line = Assert.Single(ErrorLines(run));
        Assert.StartsWith("sy11a-deps: SYV-TFM: git rev-parse --verify --end-of-options no-such-revision^{commit} failed", line, StringComparison.Ordinal);
        Assert.Equal(["SYV-TFM"], SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    // ---- SYV-TFM

    [Fact]
    public async Task A_project_with_no_declaration_exits_2_with_one_SYV_TFM_line_and_no_findingAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("src/a/a.csproj", "<Project><PropertyGroup/></Project>"), ("src/b/b.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(["sy11a-deps: SYV-TFM: src/a/a.csproj: no target framework is declared"], ErrorLines(run));
        SarifDocument sarif = SarifDocument.Read(repository.DefaultSarif);
        Assert.Equal(["SYV-TFM"], sarif.ProblemIds);
        Assert.Equal(["src/a/a.csproj: no target framework is declared"], sarif.ProblemMessages);
        Assert.Equal(0, sarif.ResultCount);
    }

    [Fact]
    public async Task Every_problem_is_a_line_and_a_notification_in_the_order_of_the_pathsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("b/b.csproj", "<Project/>"),
            ("a/a.csproj", "<Project><PropertyGroup><TargetFramework>$(X)</TargetFramework></PropertyGroup></Project>"));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            [
                "sy11a-deps: SYV-TFM: a/a.csproj: the value '$(X)' at a/a.csproj:1 references $(X), which neither file defines",
                "sy11a-deps: SYV-TFM: b/b.csproj: no target framework is declared",
            ],
            ErrorLines(run));
        Assert.Equal(["SYV-TFM", "SYV-TFM"], SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    [Fact]
    public async Task A_solution_that_lists_a_project_the_head_lacks_exits_2_Async()
    {
        const string solution = "Microsoft Visual Studio Solution File, Format Version 12.00\nProject(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"x\", \"x\\missing.csproj\", \"{11111111-1111-1111-1111-111111111111}\"\nEndProject\n";
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("app.sln", solution), ("a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(["sy11a-deps: SYV-TFM: app.sln: lists 'x/missing.csproj', which is not a blob in the repository"], ErrorLines(run));
    }

    [Fact]
    public async Task A_build_file_in_another_case_exits_2_naming_the_file_and_the_renameAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("directory.build.props", Tf("net9.0")), ("src/a/a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: directory.build.props: a build file in a different case; rename it to Directory.Build.props"],
            ErrorLines(run));
    }

    [Fact]
    public async Task A_directory_in_another_case_exits_2_naming_the_file_and_the_renameAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("SRC/Directory.Build.props", Tf("net9.0")), ("src/a/a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: SRC/Directory.Build.props: a build file in a different case; rename it to src/Directory.Build.props"],
            ErrorLines(run));
    }

    [Fact]
    public async Task A_targets_that_mentions_the_property_exits_2_Async()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"),
            ("a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: a.csproj: 'Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks"],
            ErrorLines(run));
    }

    // ---- the cross-project write end to end (issue #993)

    // The write names the moniker literally: a `Properties` list that
    // carries an expansion token is one the gate cannot read (review r40,
    // M1), for MSBuild expands it before the task parses the list, and
    // such a write is collected with no moniker the equality could ever
    // clear. The unreadable shape has its own row below.
    private static string CrossWriteTargets(string moniker)
    {
        return "<Project>\n<Target Name=\"T\">\n"
            + $"<MSBuild Projects=\"a.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Debug;TargetFramework={moniker}\" />\n"
            + "</Target>\n</Project>\n";
    }

    [Fact]
    public async Task A_targets_that_writes_a_diverging_framework_into_a_project_exits_2_naming_the_taskAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", CrossWriteTargets("net9.0")),
            ("a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: a.csproj: the MSBuild task at Directory.Build.targets:3 may set another project's target frameworks"],
            ErrorLines(run));
        Assert.Equal(["SYV-TFM"], SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    [Fact]
    public async Task A_targets_that_writes_the_moniker_the_project_itself_declares_exits_0_Async()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", CrossWriteTargets("net10.0")),
            ("a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(run.Error);
        CheckSarif sarif = Sarif(repository);
        Assert.Empty(sarif.Results);
        Assert.Empty(sarif.NotChecked);
        Assert.Empty(SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    // The write whose list the gate cannot read: the moniker the equality
    // would clear is one the gate never sees, so the write refuses
    // whatever the target declares (review r40, M1).
    [Fact]
    public async Task A_targets_that_names_the_framework_in_a_list_the_gate_cannot_read_exits_2_Async()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project>\n<Target Name=\"T\">\n"
                + "<MSBuild Projects=\"a.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=$(Configuration);TargetFramework=net10.0\" />\n"
                + "</Target>\n</Project>\n"),
            ("a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: a.csproj: the MSBuild task at Directory.Build.targets:3 may set another project's target frameworks"],
            ErrorLines(run));
        Assert.Equal(["SYV-TFM"], SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    [Fact]
    public async Task A_framework_override_outside_an_evaluated_group_exits_2_naming_value_file_and_lineAsync()
    {
        const string project = "<Project>\n<PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>\n<Target Name=\"T\">\n<PropertyGroup>\n<TargetFrameworkIdentifier>x</TargetFrameworkIdentifier>\n</PropertyGroup>\n</Target>\n</Project>";
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", project));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: a.csproj: sets TargetFrameworkIdentifier 'x' at a.csproj:5 outside a project PropertyGroup"],
            ErrorLines(run));
    }

    [Fact]
    public async Task A_control_character_of_a_quoted_value_is_shown_as_a_question_markAsync()
    {
        const string project = "<Project>\n<PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>\n<ProjectExtensions>\n<DirectoryBuildPropsPath>a\u0085b</DirectoryBuildPropsPath>\n</ProjectExtensions>\n</Project>";
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", project));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: a.csproj: sets DirectoryBuildPropsPath 'a?b' at a.csproj:4 outside a project PropertyGroup"],
            ErrorLines(run));
    }

    [Fact]
    public async Task An_import_in_a_targets_exits_2_naming_the_file_and_the_lineAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", "<Project>\n<Import Project=\"x.targets\" />\n</Project>"),
            ("a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: a.csproj: the Import at Directory.Build.targets:2 names x.targets, which is not a blob in the repository"],
            ErrorLines(run));
    }

    // ---- the head shaped like this repository's (issue #971)

    // The shape this repository has (issue #993, ruling 2026-10-30): the
    // write's `$(Name)` entry expands to one top-level literal the
    // `$(MSBuildThisFileDirectory)` token anchors, its `Properties` list
    // carrying the written moniker beside the allowlisted
    // `Configuration`, its `RemoveProperties` the solution-build globals
    // ruling 2 admits — every arm of the allowlist contract holds, and
    // the head stays clean.
    private const string ThisRepositoryTargets =
        "<Project>\n"
        + "<Import Project=\"src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.targets\" Condition=\"'$(Sy11aSelfPolicyApplies)' == 'true'\" />\n"
        + "<PropertyGroup>\n"
        + "<_Sy11aArchitectureCsproj>$(MSBuildThisFileDirectory)src/Sy11a.Analyzers.Architecture/Sy11a.Analyzers.Architecture.csproj</_Sy11aArchitectureCsproj>\n"
        + "</PropertyGroup>\n"
        + "<Target Name=\"_Sy11aLoadArchitectureAnalyzerSet\" BeforeTargets=\"BeforeCompile;CoreCompile\" DependsOnTargets=\"ResolveProjectReferences\" Condition=\"'$(Sy11aSelfPolicyApplies)' == 'true'\">\n"
        + "<MSBuild Projects=\"$(_Sy11aArchitectureCsproj)\" Targets=\"GetTargetPath\" Properties=\"Configuration=Debug;TargetFramework=netstandard2.0\" RemoveProperties=\"SolutionDir;CurrentSolutionConfigurationContents\">\n"
        + "<Output TaskParameter=\"TargetOutputs\" PropertyName=\"_Sy11aArchitectureTargetPath\" />\n"
        + "</MSBuild>\n"
        + "</Target>\n"
        + "</Project>\n";

    // The same head with the list the gate cannot read: the write
    // refuses, for the moniker the equality would clear is one the gate
    // never sees (review r40, M1).
    private const string ThisRepositoryTargetsUnreadable =
        "<Project>\n"
        + "<Import Project=\"src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.targets\" Condition=\"'$(Sy11aSelfPolicyApplies)' == 'true'\" />\n"
        + "<PropertyGroup>\n"
        + "<_Sy11aArchitectureCsproj>$(MSBuildThisFileDirectory)src/Sy11a.Analyzers.Architecture/Sy11a.Analyzers.Architecture.csproj</_Sy11aArchitectureCsproj>\n"
        + "</PropertyGroup>\n"
        + "<Target Name=\"_Sy11aLoadArchitectureAnalyzerSet\" BeforeTargets=\"BeforeCompile;CoreCompile\" DependsOnTargets=\"ResolveProjectReferences\" Condition=\"'$(Sy11aSelfPolicyApplies)' == 'true'\">\n"
        + "<MSBuild Projects=\"$(_Sy11aArchitectureCsproj)\" Targets=\"GetTargetPath\" Properties=\"Configuration=$(Configuration);TargetFramework=netstandard2.0\" RemoveProperties=\"SolutionDir;CurrentSolutionConfigurationContents\">\n"
        + "<Output TaskParameter=\"TargetOutputs\" PropertyName=\"_Sy11aArchitectureTargetPath\" />\n"
        + "</MSBuild>\n"
        + "</Target>\n"
        + "</Project>\n";

    // The targets file the import names: the inline task's body names
    // none of the escape tokens (ruling 2), so it is the stated boundary
    // of a static reader and not a refusal.
    private const string ThisRepositoryImportedTargets =
        "<Project>\n"
        + "<UsingTask TaskName=\"Sy11aComputeGeneratedCodeLines\" TaskFactory=\"RoslynCodeTaskFactory\" AssemblyFile=\"$(MSBuildBinPath)/Microsoft.Build.Tasks.Core.dll\">\n"
        + "<ParameterGroup>\n"
        + "<CompileItems ParameterType=\"Microsoft.Build.Framework.ITaskItem[]\" Required=\"true\" />\n"
        + "<BaseIntermediateOutputPath ParameterType=\"System.String\" Required=\"true\" />\n"
        + "</ParameterGroup>\n"
        + "<Task>\n"
        + "<Code><![CDATA[string content = \"CompileItems\";]]></Code>\n"
        + "</Task>\n"
        + "</UsingTask>\n"
        + "</Project>\n";

    // The project the write's entry names, declaring the moniker the
    // write writes.
    private const string ThisRepositoryArchitectureProject =
        "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>netstandard2.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n";

    // The whole self-repo-shaped head: the writing targets, the file the
    // import names and the project the write names.
    private static (string Path, string Text)[] ThisRepositoryHead()
    {
        return
        [
            ("Directory.Build.targets", ThisRepositoryTargets),
            ("src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.targets", ThisRepositoryImportedTargets),
            ("src/Sy11a.Analyzers.Architecture/Sy11a.Analyzers.Architecture.csproj", ThisRepositoryArchitectureProject),
            ("src/a/a.csproj", Tf("net10.0")),
        ];
    }

    [Fact]
    public async Task A_head_shaped_like_this_repositorys_reports_no_SYV_TFMAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ThisRepositoryHead());

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(run.Error);
        CheckSarif sarif = Sarif(repository);
        Assert.Empty(sarif.Results);
        Assert.Empty(sarif.NotChecked);
        Assert.Empty(SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    [Fact]
    public async Task A_head_shaped_like_this_repositorys_whose_write_the_gate_cannot_read_exits_2_Async()
    {
        (string Path, string Text)[] files = ThisRepositoryHead();
        files[0] = ("Directory.Build.targets", ThisRepositoryTargetsUnreadable);
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, files);

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            [
                "sy11a-deps: SYV-TFM: src/Sy11a.Analyzers.Architecture/Sy11a.Analyzers.Architecture.csproj: the MSBuild task at Directory.Build.targets:7 may set another project's target frameworks",
                "sy11a-deps: SYV-TFM: src/a/a.csproj: the MSBuild task at Directory.Build.targets:7 may set another project's target frameworks",
            ],
            ErrorLines(run));
        Assert.Equal(["SYV-TFM", "SYV-TFM"], SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    [Fact]
    public async Task The_same_head_with_an_import_that_names_no_tracked_file_exits_2_with_SYV_TFMAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.targets", ThisRepositoryTargets),
            ("src/a/a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            [
                "sy11a-deps: SYV-TFM: src/a/a.csproj: the MSBuild task at Directory.Build.targets:7 may set another project's target frameworks",
                "sy11a-deps: SYV-TFM: src/a/a.csproj: the Import at Directory.Build.targets:2 names src/Sy11a.Analyzers/buildTransitive/Sy11a.Analyzers.targets, which is not a blob in the repository",
            ],
            ErrorLines(run));
        Assert.Equal(["SYV-TFM", "SYV-TFM"], SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    // The e2e probe of the contract (issue #993): a tree carrying one
    // probe shape — here the `%XX` escape the raw lists hide (MAJOR 2) —
    // exits 2 with its one SYV-TFM.
    [Fact]
    public async Task A_head_carrying_a_probe_shape_of_the_contract_exits_2_with_SYV_TFMAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("src/a/Directory.Build.targets", "<Project>\n<Target Name=\"T\">\n<MSBuild Projects=\"../b/b.csproj\" Targets=\"GetTargetPath\" Properties=\"Target%46ramework=esc2\" />\n</Target>\n</Project>\n"),
            ("src/a/a.csproj", Tf("net10.0")),
            ("src/b/b.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: src/a/a.csproj: the MSBuild task at src/a/Directory.Build.targets:3 may set another project's target frameworks"],
            ErrorLines(run));
        Assert.Equal(["SYV-TFM"], SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    [Fact]
    public async Task An_include_in_a_response_file_exits_2_naming_the_file_and_the_lineAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.rsp", "-nologo\n  @other.rsp\n"),
            ("a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: a.csproj: the response-file include at Directory.Build.rsp:2 includes a file the gate does not read"],
            ErrorLines(run));
    }

    [Fact]
    public async Task An_obj_directory_in_another_case_exits_2_naming_the_file_and_the_renameAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("src/a/OBJ/a.csproj.g.props", "<Project />"), ("src/a/a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SYV-TFM: src/a/OBJ/a.csproj.g.props: the obj directory in a different case; rename it to src/a/obj/a.csproj.g.props"],
            ErrorLines(run));
    }

    [Fact]
    public async Task Past_100_problems_the_list_ends_with_one_closing_lineAsync()
    {
        Dictionary<string, string> files = new(StringComparer.Ordinal) { ["directory.build.props"] = Tf("net9.0") };
        for (int i = 0; i < 101; i++)
        {
            string name = "p" + i.ToString("D3", CultureInfo.InvariantCulture);
            files[$"src/{name}/{name}.csproj"] = Tf("net10.0");
        }

        using TempRepository repository = await RepositoryFiles.CreateAsync(files, Token);

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        string[] lines = ErrorLines(run);
        Assert.Equal(101, lines.Length);
        Assert.Equal("sy11a-deps: SYV-TFM: more problems not listed", lines[^1]);
        Assert.Equal(101, SarifDocument.Read(repository.DefaultSarif).ProblemIds.Count);
    }

    [Fact]
    public async Task The_problems_come_before_the_mirror_is_neededAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", "<Project/>"));

        DepsRun run = await InProcessDeps.RunAsync(
            repository.WorkDirectory,
            new FixedTimeProvider(Clock),
            MirrorFixtures.ReadOnly(MirrorDirectory(repository)),
            PlatformFixtures.AtLatestSeam(),
            Token,
            "check",
            "--full");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(["sy11a-deps: SYV-TFM: a.csproj: no target framework is declared"], ErrorLines(run));
    }

    // ---- excluded projects, from the settings of the head commit

    [Fact]
    public async Task An_excluded_project_is_a_not_checked_line_and_the_settings_header_shows_the_globAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("tests/**/fixtures/**")),
            ("tests/x/fixtures/old.csproj", Tf("net6.0")),
            ("src/a/a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        CheckSarif sarif = Sarif(repository);
        Assert.Empty(sarif.Results);
        SarifNotChecked line = Assert.Single(sarif.NotChecked);
        Assert.Equal("SYV0022", line.RuleId);
        Assert.Equal("tests/x/fixtures/old.csproj: excluded by deps.tfm.excludeProjects", line.Reason);
        SarifSetting setting = Assert.Single(sarif.Settings);
        Assert.Equal(new SarifSetting("deps.tfm.excludeProjects", "[]", "[tests/**/fixtures/**]"), setting);
        Assert.Contains("- setting: tfm exclude projects", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_settings_header_is_in_a_report_with_findings_tooAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("tests/**")),
            ("tests/old.csproj", Tf("net6.0")),
            ("src/a/a.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        CheckSarif sarif = Sarif(repository);
        _ = Assert.Single(sarif.Results);
        Assert.Equal("[tests/**]", Assert.Single(sarif.Settings).Value);
        Assert.Equal("tests/old.csproj: excluded by deps.tfm.excludeProjects", Assert.Single(sarif.NotChecked).Reason);
    }

    [Fact]
    public async Task An_excluded_project_past_its_end_of_support_does_not_failAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("fixtures/**")),
            ("fixtures/old.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(Sarif(repository).Results);
    }

    [Fact]
    public async Task A_settings_file_that_is_only_in_the_work_tree_does_not_exclude_anythingAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("fixtures/old.csproj", Tf("net9.0")));
        RepositoryFiles.Write(repository, SettingsFileName, Settings("fixtures/**"));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        CheckSarif sarif = Sarif(repository);
        _ = Assert.Single(sarif.Results);
        Assert.Empty(sarif.Settings);
        Assert.Empty(sarif.NotChecked);
    }

    [Fact]
    public async Task An_edit_of_the_committed_settings_in_the_work_tree_has_no_effectAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("fixtures/**")),
            ("fixtures/old.csproj", Tf("net9.0")));
        RepositoryFiles.Write(repository, SettingsFileName, Settings());

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal("fixtures/old.csproj: excluded by deps.tfm.excludeProjects", Assert.Single(Sarif(repository).NotChecked).Reason);
    }

    [Fact]
    public async Task A_broken_settings_file_in_the_work_tree_only_has_no_effectAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net10.0")));
        RepositoryFiles.Write(repository, SettingsFileName, "{ not json");

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
    }

    [Fact]
    public async Task With_no_settings_file_the_defaults_read_every_project_and_the_header_is_emptyAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("tests/fixtures/old.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Empty(Sarif(repository).Settings);
        Assert.DoesNotContain("- setting:", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_with_an_empty_exclude_list_is_the_defaults_and_no_deviationAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, (SettingsFileName, Settings()), ("a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(Sarif(repository).Settings);
    }

    [Fact]
    public async Task An_excluded_path_past_the_cap_is_listed_cut_and_the_whole_path_never_reaches_the_reportAsync()
    {
        string directory = new('d', 120);
        string path = $"{directory}/p.csproj";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("**")),
            (path, Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        SarifNotChecked line = Assert.Single(Sarif(repository).NotChecked);
        Assert.Equal(path[..79] + "…: excluded by deps.tfm.excludeProjects", line.Reason);
        Assert.DoesNotContain(path, line.Reason, StringComparison.Ordinal);
    }

    // The head at the cap of tracked projects (ten thousand) with one hundred
    // more paths the solution lists and the tree carries: the excluded list
    // holds ten thousand paths and the hundred past the cap are withheld, not
    // stored — the flag says that more were withheld, not how many. The
    // hundred are blobs of the tree and not projects, so they cost the head
    // no project of its own cap and are no problem when the globs leave them
    // alone.
    private static IReadOnlyDictionary<string, string> ManyExcludedFiles(int projects, int listed)
    {
        Dictionary<string, string> files = new(StringComparer.Ordinal)
        {
            [SettingsFileName] = Settings("src/**", "extra/**"),
        };
        for (int i = 0; i < projects; i++)
        {
            string name = "p" + i.ToString("D5", CultureInfo.InvariantCulture);
            files[$"src/{name}.csproj"] = Tf("net10.0");
        }

        List<string> elements = [];
        for (int i = 0; i < listed; i++)
        {
            string name = "e" + i.ToString("D5", CultureInfo.InvariantCulture);
            files[$"extra/{name}.txt"] = "text";
            elements.Add($"<Project Path=\"extra/{name}.txt\" />");
        }

        files["app.slnx"] = "<Solution>\n" + string.Join('\n', elements) + "\n</Solution>\n";
        return files;
    }

    [Fact]
    public async Task Past_the_cap_of_the_excluded_list_the_report_says_more_were_not_listedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(ManyExcludedFiles(10_000, 100), Token);

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        CheckSarif sarif = Sarif(repository);
        Assert.Empty(sarif.Results);
        Assert.Equal(101, sarif.NotChecked.Count);
        Assert.Equal("extra/e00000.txt: excluded by deps.tfm.excludeProjects", sarif.NotChecked[0].Reason);
        // The closing line is a flag, like the problem log's: it says that more were not listed and names no count.
        Assert.Equal("and more excluded paths not listed", sarif.NotChecked[^1].Reason);
        Assert.DoesNotContain(sarif.NotChecked[^1].Reason, c => char.IsDigit(c));
    }

    // ---- the exclude globs cover the solutions and the projects they list

    // The fixture solution of this repository's legacy acceptance
    // fixtures (`fixtures/legacy-windows/repo/Legacy.sln`): it lists four
    // projects the head does not carry as blobs — there the files are
    // `*.csproj.fixture` — so a head that carries the solution refuses
    // four listings until the exclude globs cover it.
    private const string LegacySlnPath = "fixtures/legacy-windows/repo/Legacy.sln";

    private const string LegacySlnDirectory = "fixtures/legacy-windows/repo/";

    private static readonly (string Name, string Path)[] _legacyProjects =
    [
        ("LegacyApp", "LegacyApp/LegacyApp.csproj"),
        ("ModernLib", "ModernLib/ModernLib.csproj"),
        ("ModernApp", "ModernApp/ModernApp.csproj"),
        ("Chained", "Chained/Chained.csproj"),
    ];

    private static string LegacySolution()
    {
        StringBuilder text = new("Microsoft Visual Studio Solution File, Format Version 12.00\n");
        foreach ((string name, string path) in _legacyProjects)
        {
            _ = text.Append("Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"").Append(name)
                .Append("\", \"").Append(path.Replace('/', '\\'))
                .Append("\", \"{11111111-1111-1111-1111-111111111111}\"\nEndProject\n");
        }

        return text.ToString();
    }

    private static string[] LegacyRefusals()
        => [.. _legacyProjects.Select(project => "sy11a-deps: SYV-TFM: " + LegacySlnPath + ": lists '" + LegacySlnDirectory + project.Path + "', which is not a blob in the repository")];

    [Fact]
    public async Task A_solution_the_globs_cover_is_not_checked_and_its_path_is_a_not_checked_lineAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("fixtures/**")),
            (LegacySlnPath, LegacySolution()),
            ("fixtures/legacy-windows/repo/LegacyApp/LegacyApp.csproj.fixture", "<Project />"),
            ("src/app/app.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Empty(ErrorLines(run));
        CheckSarif sarif = Sarif(repository);
        _ = Assert.Single(sarif.Results);
        SarifNotChecked line = Assert.Single(sarif.NotChecked);
        Assert.Equal("fixtures/legacy-windows/repo/Legacy.sln: excluded by deps.tfm.excludeProjects", line.Reason);
        Assert.Empty(SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    [Fact]
    public async Task The_same_head_without_the_globs_fails_on_the_four_listings_the_solution_carriesAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings()),
            (LegacySlnPath, LegacySolution()),
            ("fixtures/legacy-windows/repo/LegacyApp/LegacyApp.csproj.fixture", "<Project />"),
            ("src/app/app.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(LegacyRefusals(), ErrorLines(run));
        Assert.Empty(Sarif(repository).NotChecked);
    }

    [Fact]
    public async Task A_listed_project_the_globs_cover_is_skipped_and_each_of_them_is_a_not_checked_lineAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("fixtures/**/*.csproj")),
            (LegacySlnPath, LegacySolution()),
            ("fixtures/legacy-windows/repo/LegacyApp/LegacyApp.csproj.fixture", "<Project />"),
            ("src/app/app.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Empty(ErrorLines(run));
        CheckSarif sarif = Sarif(repository);
        _ = Assert.Single(sarif.Results);
        Assert.Equal(
            [
                "fixtures/legacy-windows/repo/Chained/Chained.csproj: excluded by deps.tfm.excludeProjects",
                "fixtures/legacy-windows/repo/LegacyApp/LegacyApp.csproj: excluded by deps.tfm.excludeProjects",
                "fixtures/legacy-windows/repo/ModernApp/ModernApp.csproj: excluded by deps.tfm.excludeProjects",
                "fixtures/legacy-windows/repo/ModernLib/ModernLib.csproj: excluded by deps.tfm.excludeProjects",
            ],
            sarif.NotChecked.Select(line => line.Reason),
            StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_project_the_solution_lists_and_the_globs_cover_is_one_not_checked_lineAsync()
    {
        const string solution = "Microsoft Visual Studio Solution File, Format Version 12.00\nProject(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"App\", \"src\\app\\app.csproj\", \"{11111111-1111-1111-1111-111111111111}\"\nEndProject\n";
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, Settings("**/app.csproj")),
            ("app.sln", solution),
            ("src/app/app.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckAt(repository, _afterNine), Token);

        Assert.True(run.ExitCode is 0, run.Describe());
        CheckSarif sarif = Sarif(repository);
        Assert.Empty(sarif.Results);
        SarifNotChecked line = Assert.Single(sarif.NotChecked);
        Assert.Equal("SYV0022", line.RuleId);
        Assert.Equal("src/app/app.csproj: excluded by deps.tfm.excludeProjects", line.Reason);
    }

    // ---- a settings file with a problem is SY-SETTINGS, exit 2

    [Fact]
    public async Task An_unknown_key_in_the_settings_file_exits_2_with_SY_SETTINGSAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, "{\"schemaVersion\":1,\"deps\":{\"tfm\":{\"excludeProjects\":[],\"bogus\":1}}}"),
            ("a.csproj", Tf("net10.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        string line = Assert.Single(ErrorLines(run));
        Assert.StartsWith("sy11a-deps: SY-SETTINGS: ", line, StringComparison.Ordinal);
        Assert.Contains("The key 'tfm.bogus' is unknown.", line, StringComparison.Ordinal);
        SarifDocument sarif = SarifDocument.Read(repository.DefaultSarif);
        Assert.Equal(["SY-SETTINGS"], sarif.ProblemIds);
        Assert.Equal(0, sarif.ResultCount);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"deps\":{}}")]
    [InlineData("{\"schemaVersion\":1,\"deps\":{\"tfm\":{}}}")]
    [InlineData("{\"schemaVersion\":1,\"deps\":{\"tfm\":{\"excludeProjects\":\"x\"}}}")]
    public async Task A_settings_file_the_loader_refuses_exits_2_with_SY_SETTINGS_and_reads_no_projectAsync(string text)
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFileName, text),
            ("a.csproj", "<Project/>"));

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(["SY-SETTINGS"], SarifDocument.Read(repository.DefaultSarif).ProblemIds);
        Assert.DoesNotContain("SYV-TFM", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_symlinked_settings_file_exits_2_with_SY_SETTINGS_and_is_not_followedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net10.0")));
        RepositoryFiles.Link(repository, SettingsFileName, "/etc/hostname");
        await RepositoryFiles.CommitAsync(repository, "change", Token);

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SY-SETTINGS: the settings of the head commit could not be read: sy11a-analyzers.json: a symbolic link is not read as file content"],
            ErrorLines(run));
    }

    [Fact]
    public async Task An_oversized_settings_file_exits_2_with_SY_SETTINGSAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net10.0")));
        RepositoryFiles.WriteBytes(repository, SettingsFileName, [.. Enumerable.Repeat((byte)' ', 1_048_577)]);
        await RepositoryFiles.CommitAsync(repository, "change", Token);

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(
            ["sy11a-deps: SY-SETTINGS: the settings of the head commit could not be read: sy11a-analyzers.json: 1048577 bytes, over the limit of 1048576 bytes"],
            ErrorLines(run));
    }

    [Fact]
    public async Task A_gitlink_under_the_settings_name_exits_2_with_SY_SETTINGSAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net10.0")));
        await RepositoryFiles.StageAsync(repository, Token);
        await RepositoryFiles.StageGitlinkAsync(repository, SettingsFileName, Token);
        await RepositoryFiles.CommitStagedAsync(repository, "change", Token);

        DepsRun run = await InProcessDeps.RunAsync(FullCheck(repository), Token);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.StartsWith("sy11a-deps: SY-SETTINGS: the settings of the head commit could not be read: ", Assert.Single(ErrorLines(run)), StringComparison.Ordinal);
    }

    // ---- the mirror's channels

    [Fact]
    public async Task A_platform_channel_the_index_does_not_list_stays_whole_or_nothing_while_a_framework_channel_isntAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net8.0")));

        DepsRun lenient = await InProcessDeps.RunAsync(FullCheck(repository), Token);
        DepsRun strict = await InProcessDeps.RunAsync(FullCheckOn(repository, PlatformFixtures.Of([PlatformFixtures.LatestRuntime, "8.0.1"], ["10.0.403"])), Token);

        Assert.True(lenient.ExitCode is 0, lenient.Describe());
        Assert.True(strict.ExitCode is 2, strict.Describe());
        Assert.Equal(["sy11a-deps: SYV-MIRROR: 8.0: no mirror source for the channel"], ErrorLines(strict));
    }

    [Fact]
    public async Task A_framework_channel_the_index_lists_but_whose_file_is_missing_is_SYV_MIRROR_Async()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Tf("net9.0")));
        MirrorFixtures.Seed(MirrorDirectory(repository), Clock);
        File.Delete(Path.Combine(MirrorDirectory(repository), MirrorFixtures.ChannelsFile9));
        File.Delete(Path.Combine(MirrorDirectory(repository), MirrorFixtures.Sidecar(MirrorFixtures.ChannelsFile9)));

        DepsRun run = await InProcessDeps.RunAsync(
            repository.WorkDirectory,
            new FixedTimeProvider(Clock),
            MirrorFixtures.ReadOnly(MirrorDirectory(repository)),
            PlatformFixtures.AtLatestSeam(),
            Token,
            "check",
            "--full");

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Equal(["sy11a-deps: SYV-MIRROR: dotnet-releases-9.0: missing"], ErrorLines(run));
        Assert.Equal(["SYV-MIRROR"], SarifDocument.Read(repository.DefaultSarif).ProblemIds);
    }

    [Fact]
    public async Task A_host_finding_and_a_project_finding_are_one_reportAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("src/a/a.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(FullCheckOn(repository, PlatformFixtures.Of(["10.0.6"], ["10.0.403"])), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        CheckSarif sarif = Sarif(repository);
        Assert.Equal(["SYV0020"], sarif.Results.Select(r => r.RuleId), StringComparer.Ordinal);
        Assert.Equal("src/a/a.csproj", Assert.Single(sarif.Advisory, a => string.Equals(a.Kind, "SYV0022", StringComparison.Ordinal)).Path);
    }

    [Fact]
    public async Task A_host_finding_and_an_SYV0022_error_are_both_in_the_report_and_both_rules_are_namedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("src/a/a.csproj", Tf("net9.0")));

        DepsRun run = await InProcessDeps.RunAsync(Seeded(repository, _afterNine, PlatformFixtures.Of(["10.0.6"], ["10.0.403"]), "check", "--full"), Token);

        Assert.True(run.ExitCode is 1, run.Describe());
        Assert.Equal(["SYV0020", "SYV0022"], Sarif(repository).Results.Select(r => r.RuleId).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(["SYV0020", "SYV0022"], SarifDocument.Read(repository.DefaultSarif).RuleIds);
    }
}
