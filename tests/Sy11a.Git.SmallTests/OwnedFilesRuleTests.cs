using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.OwnedFilesRuleTestSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0109, a file a tool writes edited by hand (0010 R-062, R-012): the release-please part, the legislator part, the
/// legislator upgrade signal and the fix texts.
/// </summary>
public sealed class OwnedFilesRuleTests
{
    private const string ConfigPath = ".release-please/config.json";

    private const string RootConfigPath = "release-please-config.json";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The run over the given paths, each one modified.
    private static RunContext ContextOf(
        string[] changed,
        Dictionary<string, string> files,
        bool releasePlease = true,
        string branch = "feature/x",
        string title = "fix: x")
        => Context(changed.Select(static path => Modified(path)), files, releasePlease, branch, title);

    private static string ConfigWithExtra(string extraFiles, string package = ".", string extra = "")
        => "{ \"packages\": { \"" + package + "\": { " + extra + "\"extra-files\": " + extraFiles + " } } }";

    [Fact]
    public void The_rule_is_SYG0109_and_needs_the_diff()
    {
        OwnedFilesRule rule = new();

        Assert.Equal("SYG0109", rule.Info.Id);
        Assert.Equal(RuleInputs.Diff, rule.Needs);
    }

    [Theory]
    [InlineData("CHANGELOG.md")]
    [InlineData(".release-please-manifest.json")]
    [InlineData(".release-please/manifest.json")]
    public async Task A_fixed_release_please_path_is_a_findingAsync(string path)
    {
        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf([path], Empty()), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0109", finding.RuleId);
        Assert.Equal(path, finding.Path);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task With_release_please_off_the_release_please_paths_are_cleanAsync()
    {
        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["CHANGELOG.md", ".release-please-manifest.json"], Empty(), releasePlease: false), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_string_extra_file_of_the_config_is_a_findingAsync()
    {
        Dictionary<string, string> files = Both(Empty(), ConfigPath, ConfigWithExtra("[\"version.txt\"]"), ConfigWithExtra("[\"version.txt\"]"));
        _ = Both(files, "version.txt", Marked("1"), Marked("2"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["version.txt", "src/a.cs"], files), Token);

        Assert.Equal("version.txt", Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task An_object_extra_file_of_the_config_is_a_findingAsync()
    {
        string config = ConfigWithExtra("[{ \"type\": \"json\", \"path\": \"meta/v.json\" }]");
        Dictionary<string, string> files = Both(Empty(), RootConfigPath, config, config);

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["meta/v.json"], files), Token);

        Assert.Equal("meta/v.json", Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task An_extra_file_of_a_package_path_other_than_dot_is_joined_to_the_packageAsync()
    {
        string config = ConfigWithExtra("[\"v.txt\"]", package: "src/lib");
        Dictionary<string, string> files = Both(Empty(), ConfigPath, config, config);
        _ = Both(files, "src/lib/v.txt", Marked("1"), Marked("2"));
        _ = Both(files, "v.txt", Marked("1"), Marked("2"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["src/lib/v.txt", "v.txt"], files), Token);

        Assert.Equal("src/lib/v.txt", Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task A_changelog_path_of_a_package_is_a_findingAsync()
    {
        string config = ConfigWithExtra("[]", package: "src/lib", extra: "\"changelog-path\": \"docs/CHANGES.md\", ");
        Dictionary<string, string> files = Both(Empty(), ConfigPath, config, config);

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["src/lib/docs/CHANGES.md"], files), Token);

        Assert.Equal("src/lib/docs/CHANGES.md", Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task An_extra_file_listed_only_at_the_base_still_countsAsync()
    {
        Dictionary<string, string> files = Empty();
        files[BaseSha + ":" + ConfigPath] = ConfigWithExtra("[\"version.txt\"]");
        files[HeadSha + ":" + ConfigPath] = ConfigWithExtra("[]");
        _ = Both(files, "version.txt", Marked("1"), Marked("2"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["version.txt"], files), Token);

        Assert.Equal("version.txt", Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task An_extra_file_listed_only_at_the_head_still_countsAsync()
    {
        Dictionary<string, string> files = Empty();
        files[HeadSha + ":" + ConfigPath] = ConfigWithExtra("[\"version.txt\"]");
        _ = Both(files, "version.txt", Marked("1"), Marked("2"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["version.txt"], files), Token);

        _ = Assert.Single(outcome.Findings);
    }

    [Fact]
    public async Task A_changed_Version_value_in_a_csproj_at_both_sides_is_a_findingAsync()
    {
        Dictionary<string, string> files = Both(
            Empty(),
            "src/A/A.csproj",
            "<Project><PropertyGroup><Version>1.0.0</Version></PropertyGroup></Project>",
            "<Project><PropertyGroup><Version>1.1.0</Version></PropertyGroup></Project>");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["src/A/A.csproj"], files), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("src/A/A.csproj", finding.Path);
        Assert.Contains("<Version>", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_added_csproj_with_a_Version_is_cleanAsync()
    {
        Dictionary<string, string> files = Empty();
        files[HeadSha + ":src/A/A.csproj"] = "<Project><Version>1.0.0</Version></Project>";

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Added("src/A/A.csproj")], files, releasePlease: true), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_csproj_deleted_at_the_head_is_cleanAsync()
    {
        Dictionary<string, string> files = Empty();
        files[BaseSha + ":src/A/A.csproj"] = "<Project><Version>1.0.0</Version></Project>";

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([new ChangedPath("src/A/A.csproj", 'D')], files, releasePlease: true), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_changed_PackageVersion_only_is_cleanAsync()
    {
        Dictionary<string, string> files = Both(
            Empty(),
            "src/A/A.csproj",
            "<Project><PackageVersion>1.0.0</PackageVersion></Project>",
            "<Project><PackageVersion>2.0.0</PackageVersion></Project>");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["src/A/A.csproj"], files), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task The_same_Version_with_other_edits_is_cleanAsync()
    {
        Dictionary<string, string> files = Both(
            Empty(),
            "src/A/A.csproj",
            "<Project><Version>1.0.0</Version><Nullable>enable</Nullable></Project>",
            "<Project><Version>1.0.0</Version><Nullable>disable</Nullable></Project>");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["src/A/A.csproj"], files), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task With_release_please_off_a_changed_Version_is_cleanAsync()
    {
        Dictionary<string, string> files = Both(Empty(), "A.csproj", "<Version>1.0.0</Version>", "<Version>1.1.0</Version>");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["A.csproj"], files, releasePlease: false), Token);

        Assert.Empty(outcome.Findings);
    }

    [Theory]
    [InlineData(BaseSha)]
    [InlineData(HeadSha)]
    public async Task An_invalid_release_please_config_is_a_problemAsync(string revision)
    {
        Dictionary<string, string> files = Empty();
        files[revision + ":" + ConfigPath] = "{ not json";

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["src/a.cs"], files), Token);

        Assert.NotNull(outcome.Problem);
        Assert.Equal("SYG-OWNED", outcome.Problem.Id);
        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_release_please_config_of_a_wrong_shape_is_a_problemAsync()
    {
        Dictionary<string, string> files = Both(Empty(), RootConfigPath, "[]", "[]");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["src/a.cs"], files), Token);

        Assert.Equal("SYG-OWNED", outcome.Problem?.Id);
    }

    [Theory]
    [InlineData("release-please--branches--main", "fix: x")]
    [InlineData("dependabot/nuget/x", "fix: x")]
    [InlineData("feature/x", "chore(main): release 1.2.3")]
    public async Task A_bot_branch_or_release_title_is_cleanAsync(string branch, string title)
    {
        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["CHANGELOG.md"], Empty(), branch: branch, title: title), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_change_with_no_paths_or_no_git_is_cleanAsync()
    {
        RunContext none = Context([], Empty(), releasePlease: true);
        RunContext noGit = Context([Modified("CHANGELOG.md")], Empty(), releasePlease: true) with { Git = null };

        Assert.Empty((await new OwnedFilesRule().CheckAsync(none, Token)).Findings);
        Assert.Empty((await new OwnedFilesRule().CheckAsync(noGit, Token)).Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lowered_legislator_version_gives_findingsAsync(bool releasePlease)
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorJson("1.5.0", "AGENTS.md"),
            LegislatorJson("1.4.0", "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("AGENTS.md", finding.Path);
        Assert.Empty(outcome.Advisory);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unchanged_legislator_version_gives_findingsAsync(bool releasePlease)
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorJson("1.4.0", "AGENTS.md"),
            LegislatorJson("1.4.0", "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease), Token);

        _ = Assert.Single(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_raised_legislator_version_is_one_advisory_and_no_findingAsync(bool releasePlease)
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorJson("1.4.0", "AGENTS.md", "docs/ai/rules.md"),
            LegislatorJson("1.5.0", "AGENTS.md", "docs/ai/rules.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context(
            [Modified("AGENTS.md"), Modified("docs/ai/rules.md"), Modified("src/a.cs")],
            files,
            releasePlease), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
        AdvisorySignal signal = Assert.Single(outcome.Advisory);
        Assert.Equal("legislator-upgrade", signal.Kind);
        Assert.Equal("docs/ai/manifest.json", signal.Path);
        Assert.Contains("AGENTS.md", signal.Detail, StringComparison.Ordinal);
        Assert.Contains("docs/ai/rules.md", signal.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("src/a.cs", signal.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unparsable_head_version_is_a_problemAsync()
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorJson("1.4.0", "AGENTS.md"),
            LegislatorJson("next", "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        Assert.Equal("SYG-OWNED", outcome.Problem?.Id);
        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task An_unparsable_base_version_is_a_problem_with_the_fix_tailAsync()
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorJson("next", "AGENTS.md"),
            LegislatorJson("1.4.0", "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        Assert.Equal("SYG-OWNED", outcome.Problem?.Id);
        Assert.Contains("'next' at the base does not parse", outcome.Problem?.Message, StringComparison.Ordinal);
        Assert.EndsWith(BaseTail, outcome.Problem?.Message, StringComparison.Ordinal);
        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task An_unparsable_head_version_has_no_fix_tailAsync()
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorJson("1.4.0", "AGENTS.md"),
            LegislatorJson("next", "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        Assert.Contains("at the head does not parse", outcome.Problem?.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("operator merge", outcome.Problem?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_head_manifest_with_no_version_gives_findingsAsync()
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorJson("1.4.0", "AGENTS.md"),
            LegislatorJson(version: null, "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        _ = Assert.Single(outcome.Findings);
        Assert.Empty(outcome.Advisory);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task The_owned_set_is_the_union_of_the_base_and_the_head_listsAsync()
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorJson("1.4.0", "only-base.md"),
            LegislatorJson("1.4.0", "only-head.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("only-base.md"), Modified("only-head.md"), Modified("other.md")], files, releasePlease: false), Token);

        Assert.Equal(["only-base.md", "only-head.md"], outcome.Findings.Select(static finding => finding.Path).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_path_owned_by_both_tools_is_one_finding_the_release_please_oneAsync()
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorJson("1.4.0", "CHANGELOG.md"),
            LegislatorJson("1.4.0", "CHANGELOG.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("CHANGELOG.md")], files, releasePlease: true), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Contains("release-please", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_invalid_legislator_manifest_is_a_problemAsync()
    {
        Dictionary<string, string> files = Both(Empty(), LegislatorManifest, "{ nope", "{ nope");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        Assert.Equal("SYG-OWNED", outcome.Problem?.Id);
    }

    [Fact]
    public async Task A_modified_path_is_restored_from_the_base_in_a_new_commitAsync()
    {
        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["CHANGELOG.md"], Empty()), Token);

        FindingDetails details = Assert.Single(outcome.Findings).Details!;
        Assert.StartsWith("git checkout base -- ", details.FixCommand, StringComparison.Ordinal);
        Assert.EndsWith("git commit -m 'chore: restore CHANGELOG.md'", details.FixCommand, StringComparison.Ordinal);
        Assert.Equal("safe", details.FixSafety);
        Assert.Equal("CHANGELOG.md", details.Subject);
    }

    [Fact]
    public async Task An_added_path_is_removed_with_git_rmAsync()
    {
        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Added(".release-please-manifest.json")], Empty(), releasePlease: true), Token);

        FindingDetails details = Assert.Single(outcome.Findings).Details!;
        Assert.StartsWith("git rm ", details.FixCommand, StringComparison.Ordinal);
        Assert.Contains(".release-please-manifest.json", details.FixCommand, StringComparison.Ordinal);
        Assert.DoesNotContain("git checkout", details.FixCommand, StringComparison.Ordinal);
        Assert.Equal("safe", details.FixSafety);
    }

    private static string Marked(string version) => "v = " + version + " # x-release-please-version\n";

    private const string Csproj = "src/A/A.csproj";

    private static string Project(string version, string download) =>
        "<Project>\n  <PropertyGroup>\n    <Version>" + version + "</Version> <!-- x-release-please-version -->\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageDownload Include=\"" + download + "\" />\n  </ItemGroup>\n</Project>";

    private static Dictionary<string, string> GenericFiles(string baseText, string headText, string path = Csproj)
    {
        string config = ConfigWithExtra("[\"" + path + "\"]");
        return Both(Both(Empty(), ConfigPath, config, config), path, baseText, headText);
    }

    [Fact]
    public async Task An_edit_of_an_annotated_line_of_a_generic_extra_file_is_a_findingAsync()
    {
        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf([Csproj], GenericFiles(Project("0.30.1", "x"), Project("0.31.0", "x"))), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal(Csproj, finding.Path);
        Assert.Contains("x-release-please", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unannotated_edit_of_a_generic_extra_file_is_cleanAsync()
    {
        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf([Csproj], GenericFiles(Project("0.30.1", "x"), Project("0.30.1", "y"))), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Theory]
    [InlineData("    <Version>0.30.1</Version>")]
    [InlineData("    <Version>0.30.1</Version> <!-- x-release-please-major -->")]
    public async Task Removing_or_altering_a_marker_is_a_findingAsync(string replacement)
    {
        string baseText = Project("0.30.1", "x");
        string headText = baseText.Replace("    <Version>0.30.1</Version> <!-- x-release-please-version -->", replacement, StringComparison.Ordinal);

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf([Csproj], GenericFiles(baseText, headText)), Token);

        _ = Assert.Single(outcome.Findings);
    }

    [Fact]
    public async Task Unbalanced_markers_at_the_head_are_a_problemAsync()
    {
        const string baseText = "# x-release-please-start-version\nv = 1\n# x-release-please-end\n";
        const string headText = "# x-release-please-start-version\nv = 1\n";

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["v.txt"], GenericFiles(baseText, headText, "v.txt")), Token);

        Assert.Equal("SYG-OWNED", outcome.Problem?.Id);
        Assert.Contains("v.txt", outcome.Problem?.Message, StringComparison.Ordinal);
        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task Unbalanced_markers_at_the_base_fail_closed_with_a_findingAsync()
    {
        const string baseText = "# x-release-please-start-version\nv = 1\n";
        const string headText = "# x-release-please-start-version\nv = 1\n# x-release-please-end\n";

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["v.txt"], GenericFiles(baseText, headText, "v.txt")), Token);

        _ = Assert.Single(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task An_added_or_a_deleted_generic_file_is_cleanAsync()
    {
        string config = ConfigWithExtra("[\"" + Csproj + "\"]");
        Dictionary<string, string> added = Both(Empty(), ConfigPath, config, config);
        added[HeadSha + ":" + Csproj] = Project("1.0.0", "x");
        Dictionary<string, string> deleted = Both(Empty(), ConfigPath, config, config);
        deleted[BaseSha + ":" + Csproj] = Project("1.0.0", "x");

        Assert.Empty((await new OwnedFilesRule().CheckAsync(Context([Added(Csproj)], added, releasePlease: true), Token)).Findings);
        Assert.Empty((await new OwnedFilesRule().CheckAsync(Context([new ChangedPath(Csproj, 'D')], deleted, releasePlease: true), Token)).Findings);
    }

    [Fact]
    public async Task A_typed_extra_file_is_whole_file_even_for_an_unannotated_editAsync()
    {
        string config = ConfigWithExtra("[{ \"type\": \"json\", \"path\": \"meta/v.json\" }]");
        Dictionary<string, string> files = Both(Both(Empty(), ConfigPath, config, config), "meta/v.json", "{ \"a\": 1 }", "{ \"a\": 2 }");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["meta/v.json"], files), Token);

        Assert.Contains("written by release-please", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_whole_file_glob_matches_changed_pathsAsync()
    {
        string config = ConfigWithExtra("[{ \"type\": \"json\", \"path\": \"meta/*.json\", \"glob\": true }]");
        Dictionary<string, string> files = Both(Empty(), ConfigPath, config, config);

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["meta/a.json", "meta/sub/b.json", "other/c.json"], files), Token);

        Assert.Equal("meta/a.json", Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task A_generic_glob_matches_changed_paths_on_annotated_lines_onlyAsync()
    {
        string config = ConfigWithExtra("[{ \"path\": \"src/**/*.csproj\", \"glob\": true }]");
        Dictionary<string, string> files = Both(Empty(), ConfigPath, config, config);
        _ = Both(files, "src/A/A.csproj", Project("1.0.0", "x"), Project("1.1.0", "x"));
        _ = Both(files, "src/B/B.csproj", Project("1.0.0", "x"), Project("1.0.0", "y"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["src/A/A.csproj", "src/B/B.csproj"], files), Token);

        Assert.Equal("src/A/A.csproj", Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task A_leading_slash_extra_file_is_root_relative_inside_a_packageAsync()
    {
        string config = ConfigWithExtra("[{ \"type\": \"json\", \"path\": \"/meta.json\" }]", package: "pkg");
        Dictionary<string, string> files = Both(Empty(), ConfigPath, config, config);

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["meta.json", "pkg/meta.json"], files), Token);

        Assert.Equal("meta.json", Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task The_top_level_extra_files_and_changelog_path_are_defaults_for_a_packageAsync()
    {
        const string config = "{ \"changelog-path\": \"LOG.md\", \"extra-files\": [{ \"type\": \"json\", \"path\": \"v.json\" }], \"packages\": { \"pkg\": {} } }";
        Dictionary<string, string> files = Both(Empty(), ConfigPath, config, config);

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["pkg/LOG.md", "pkg/v.json", "pkg/CHANGELOG.md"], files), Token);

        Assert.Equal(["pkg/LOG.md", "pkg/v.json"], outcome.Findings.Select(static finding => finding.Path).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_config_without_packages_is_the_root_packageAsync()
    {
        const string config = "{ \"changelog-path\": \"docs/LOG.md\", \"extra-files\": [{ \"type\": \"json\", \"path\": \"v.json\" }] }";
        Dictionary<string, string> files = Both(Empty(), RootConfigPath, config, config);

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["docs/LOG.md", "v.json"], files), Token);

        Assert.Equal(2, outcome.Findings.Count);
    }

    [Fact]
    public async Task Deleting_the_release_please_config_and_editing_the_changelog_is_a_finding_with_release_please_offAsync()
    {
        Dictionary<string, string> files = Empty();
        files[BaseSha + ":" + ConfigPath] = ConfigWithExtra("[]");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context(
            [new ChangedPath(ConfigPath, 'D'), Modified("CHANGELOG.md")],
            files,
            releasePlease: false), Token);

        Assert.Equal("CHANGELOG.md", Assert.Single(outcome.Findings).Path);
    }

    [Theory]
    [InlineData("24", "25", true)]
    [InlineData("25", "24", false)]
    [InlineData("24", "24", false)]
    public async Task An_integer_legislator_version_raise_is_an_advisory_and_a_lowering_or_no_change_is_a_findingAsync(string baseVersion, string headVersion, bool raised)
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorRaw(baseVersion, "AGENTS.md"),
            LegislatorRaw(headVersion, "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        Assert.Null(outcome.Problem);
        Assert.Equal(raised ? 0 : 1, outcome.Findings.Count);
        Assert.Equal(raised ? 1 : 0, outcome.Advisory.Count);
    }

    [Theory]
    [InlineData("1.4.0", "1.5.0", true)]
    [InlineData("1.5.0", "1.4.0", false)]
    [InlineData("24", "24.1", true)]
    [InlineData("24.1", "25", true)]
    [InlineData("25", "24.9", false)]
    [InlineData("24.0", "24", false)]
    public async Task A_dotted_or_mixed_legislator_version_compares_integers_as_n_dot_0Async(string baseVersion, string headVersion, bool raised)
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorJson(baseVersion, "AGENTS.md"),
            LegislatorJson(headVersion, "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        Assert.Equal(raised, outcome.Advisory.Count is 1);
        Assert.Equal(raised, outcome.Findings.Count is 0);
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("true")]
    [InlineData("-1")]
    public async Task A_fraction_bool_or_negative_legislator_version_is_a_problemAsync(string literal)
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorRaw("24", "AGENTS.md"),
            LegislatorRaw(literal, "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        Assert.Equal("SYG-OWNED", outcome.Problem?.Id);
        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task An_unparsable_base_version_is_a_problem_that_names_the_baseAsync()
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorJson("next", "AGENTS.md"),
            LegislatorJson("1.5.0", "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        Assert.Equal("SYG-OWNED", outcome.Problem?.Id);
        Assert.Contains("'next' at the base", outcome.Problem?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_base_manifest_without_a_version_is_no_upgrade_and_gives_findingsAsync()
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorJson(version: null, "AGENTS.md"),
            LegislatorJson("1.5.0", "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        _ = Assert.Single(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_manifest_deleted_at_the_head_still_owns_the_base_listAsync()
    {
        Dictionary<string, string> files = Empty();
        files[BaseSha + ":" + LegislatorManifest] = LegislatorJson("1.4.0", "AGENTS.md");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([new ChangedPath(LegislatorManifest, 'D'), Modified("AGENTS.md")], files, releasePlease: false), Token);

        Assert.Equal("AGENTS.md", Assert.Single(outcome.Findings).Path);
        Assert.Empty(outcome.Advisory);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task An_upgrade_advisory_names_the_head_version_and_the_count_and_lists_the_pathsAsync()
    {
        Dictionary<string, string> files = Both(
            Empty(),
            LegislatorManifest,
            LegislatorRaw("24", "AGENTS.md", "docs/ai/rules.md"),
            LegislatorRaw("25", "AGENTS.md", "docs/ai/rules.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context(
            [Modified("AGENTS.md"), Modified("docs/ai/rules.md"), Modified("src/a.cs")],
            files,
            releasePlease: false), Token);

        AdvisorySignal signal = Assert.Single(outcome.Advisory);
        Assert.Equal("a legislator upgrade to 25 changes 2 owned file(s)", signal.Message);
        Assert.Equal("AGENTS.md, docs/ai/rules.md", signal.Detail);
        Assert.Equal(0, signal.Line);
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("3")]
    public async Task A_first_install_is_one_advisory_with_the_version_and_the_countAsync(string version)
    {
        Dictionary<string, string> files = Empty();
        files[HeadSha + ":" + LegislatorManifest] = LegislatorJson(version, "AGENTS.md", "docs/ai/rules.md");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context(
            [Added(LegislatorManifest), Added("AGENTS.md"), Added("docs/ai/rules.md"), Added("src/a.cs")],
            files,
            releasePlease: false), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
        AdvisorySignal signal = Assert.Single(outcome.Advisory);
        Assert.Equal($"a legislator install at {version} adds 2 owned file(s)", signal.Message);
        Assert.Equal("legislator-upgrade", signal.Kind);
        Assert.Equal("AGENTS.md, docs/ai/rules.md", signal.Detail);
    }

    [Fact]
    public async Task A_first_install_that_touches_no_owned_file_is_cleanAsync()
    {
        Dictionary<string, string> files = Empty();
        files[HeadSha + ":" + LegislatorManifest] = LegislatorJson("1.0.0", "AGENTS.md");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Added(LegislatorManifest)], files, releasePlease: false), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
        Assert.Null(outcome.Problem);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("next")]
    public async Task A_first_install_with_no_version_or_an_unparsable_one_is_a_problemAsync(string? version)
    {
        Dictionary<string, string> files = Empty();
        files[HeadSha + ":" + LegislatorManifest] = LegislatorJson(version, "AGENTS.md");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Added("AGENTS.md")], files, releasePlease: false), Token);

        Assert.Equal("SYG-OWNED", outcome.Problem?.Id);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_deleted_owned_path_is_restored_from_the_baseAsync()
    {
        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([new ChangedPath("CHANGELOG.md", 'D')], Empty(), releasePlease: true), Token);

        FindingDetails details = Assert.Single(outcome.Findings).Details!;
        Assert.StartsWith("git checkout base -- 'CHANGELOG.md'", details.FixCommand, StringComparison.Ordinal);
        Assert.Equal("safe", details.FixSafety);
    }

    [Fact]
    public async Task A_git_that_cannot_read_is_the_SYG_GIT_problemAsync()
    {
        RunContext context = Context([Modified("CHANGELOG.md")], Empty(), releasePlease: true, readFailsWith: "boom");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(context, Token);

        Assert.Equal("SYG-GIT", outcome.Problem?.Id);
        Assert.StartsWith("SYG0109 could not read the repository", outcome.Problem?.Message, StringComparison.Ordinal);
        Assert.Contains("boom", outcome.Problem?.Message, StringComparison.Ordinal);
        Assert.Empty(outcome.Findings);
    }

    private const string BaseTail = " A base that does not parse fails every pull request, this one too: the fix needs an operator merge.";

    private const string UnmarkedProject = "<Project>\n  <PropertyGroup>\n    <Version>VERSION</Version>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageDownload Include=\"DOWNLOAD\" />\n  </ItemGroup>\n</Project>";

    private static string Unmarked(string version, string download, string versionElement = "<Version>")
    {
        return UnmarkedProject
            .Replace("<Version>VERSION", versionElement + version, StringComparison.Ordinal)
            .Replace("DOWNLOAD", download, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unmarked_Version_changed_in_a_generic_csproj_is_a_findingAsync()
    {
        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf([Csproj], GenericFiles(Unmarked("1.0.0", "x"), Unmarked("1.1.0", "x"))), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal(Csproj, finding.Path);
        Assert.Contains("<Version>", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unmarked_Version_line_added_to_a_generic_csproj_is_a_findingAsync()
    {
        const string baseText = "<Project>\n  <PropertyGroup>\n  </PropertyGroup>\n</Project>";

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf([Csproj], GenericFiles(baseText, Unmarked("1.0.0", "x"))), Token);

        Assert.Equal(Csproj, Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task A_PackageDownload_edit_in_a_generic_csproj_is_cleanAsync()
    {
        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf([Csproj], GenericFiles(Unmarked("1.0.0", "x"), Unmarked("1.0.0", "y"))), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_Version_with_attributes_counts_as_a_version_lineAsync()
    {
        const string element = "<Version Condition=\"'$(Configuration)' == 'Release'\">";

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf([Csproj], GenericFiles(Unmarked("1.0.0", "x", element), Unmarked("1.1.0", "x", element))), Token);

        Assert.Contains("<Version>", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("x-release-please-start-version")]
    [InlineData("x-release-please-start-major")]
    [InlineData("x-release-please-start-minor")]
    [InlineData("x-release-please-start-patch")]
    [InlineData("x-release-please-start-date")]
    [InlineData("x-release-please-start-version-date")]
    public async Task Any_start_marker_opens_a_block_that_the_end_marker_closesAsync(string start)
    {
        string baseText = "a\n# " + start + "\nd = 2025\n# x-release-please-end\nb\n";
        Dictionary<string, string> inside = GenericFiles(baseText, baseText.Replace("d = 2025", "d = 2026", StringComparison.Ordinal), "v.txt");
        Dictionary<string, string> after = GenericFiles(baseText, baseText.Replace("b\n", "c\n", StringComparison.Ordinal), "v.txt");

        RuleOutcome insideOutcome = await new OwnedFilesRule().CheckAsync(ContextOf(["v.txt"], inside), Token);
        RuleOutcome afterOutcome = await new OwnedFilesRule().CheckAsync(ContextOf(["v.txt"], after), Token);

        _ = Assert.Single(insideOutcome.Findings);
        Assert.Null(insideOutcome.Problem);
        Assert.Empty(afterOutcome.Findings);
        Assert.Null(afterOutcome.Problem);
    }

    [Theory]
    [InlineData("/docs/LOG.md", "docs/LOG.md")]
    [InlineData("/CHANGELOG.md", "CHANGELOG.md")]
    public async Task A_root_relative_changelog_path_resolves_to_the_repository_rootAsync(string configured, string rootChangelog)
    {
        string config = ConfigWithExtra("[]", package: "pkg", extra: "\"changelog-path\": \"" + configured + "\", ");
        Dictionary<string, string> files = Both(Empty(), ConfigPath, config, config);

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf([rootChangelog, "pkg/" + rootChangelog], files), Token);

        Assert.Equal(rootChangelog, Assert.Single(outcome.Findings).Path);
    }

    [Theory]
    [InlineData(BaseSha, "at the base revision", true)]
    [InlineData(HeadSha, "at the head revision", false)]
    public async Task A_config_that_does_not_parse_names_its_revision_and_only_the_base_has_the_fix_tailAsync(string brokenRevision, string revisionText, bool hasFixTail)
    {
        Dictionary<string, string> files = Empty();
        files[brokenRevision + ":" + ConfigPath] = "{ not json";

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["src/a.cs"], files), Token);

        AssertParseProblem(outcome, revisionText, hasFixTail);
    }

    [Theory]
    [InlineData(BaseSha, HeadSha, "at the base revision", true)]
    [InlineData(HeadSha, BaseSha, "at the head revision", false)]
    public async Task A_manifest_that_does_not_parse_names_its_revision_and_only_the_base_has_the_fix_tailAsync(string brokenRevision, string validRevision, string revisionText, bool hasFixTail)
    {
        Dictionary<string, string> files = Empty();
        files[brokenRevision + ":" + LegislatorManifest] = "{ nope";
        files[validRevision + ":" + LegislatorManifest] = LegislatorJson("1.0.0", "AGENTS.md");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        AssertParseProblem(outcome, revisionText, hasFixTail);
    }

    private static void AssertParseProblem(RuleOutcome outcome, string revisionText, bool hasFixTail)
    {
        Assert.Equal("SYG-OWNED", outcome.Problem?.Id);
        Assert.Contains(revisionText, outcome.Problem?.Message, StringComparison.Ordinal);
        if (hasFixTail)
        {
            Assert.EndsWith(BaseTail, outcome.Problem?.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("operator merge", outcome.Problem?.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_generic_msbuild_extra_file_is_read_once_at_the_base_and_once_at_the_headAsync()
    {
        Dictionary<string, string> files = GenericFiles(Project("0.30.1", "x"), Project("0.31.0", "x"));

        (RuleOutcome outcome, string[] reads) = await CheckAndReadsOfCsprojAsync(files);

        _ = Assert.Single(outcome.Findings);
        Assert.Equal(["read:" + BaseSha + ":" + Csproj, "read:" + HeadSha + ":" + Csproj], reads, StringComparer.Ordinal);
    }

    [Fact]
    public async Task A_generic_file_missing_at_the_base_reads_nothing_at_the_headAsync()
    {
        Dictionary<string, string> files = GenericFiles(Project("0.30.1", "x"), Project("0.31.0", "x"));
        _ = files.Remove(BaseSha + ":" + Csproj);

        (RuleOutcome outcome, string[] reads) = await CheckAndReadsOfCsprojAsync(files);

        Assert.Empty(outcome.Findings);
        Assert.Equal(["read:" + BaseSha + ":" + Csproj], reads, StringComparer.Ordinal);
    }

    private static async Task<(RuleOutcome Outcome, string[] Reads)> CheckAndReadsOfCsprojAsync(Dictionary<string, string> files)
    {
        RunContext context = Context([Modified(Csproj)], files, releasePlease: true);
        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(context, Token);
        string[] reads = [.. Assert.IsType<FakeGitReader>(context.Git).Reads.Where(static read => read.EndsWith(Csproj, StringComparison.Ordinal))];
        return (outcome, reads);
    }

    [Fact]
    public async Task A_path_generic_at_the_base_and_typed_at_the_head_is_a_whole_fileAsync()
    {
        string baseConfig = ConfigWithExtra("[\"meta/v.json\"]");
        string headConfig = ConfigWithExtra("[{ \"type\": \"json\", \"path\": \"meta/v.json\" }]");
        Dictionary<string, string> files = Both(Empty(), ConfigPath, baseConfig, headConfig);
        _ = Both(files, "meta/v.json", "{ \"a\": 1 }", "{ \"a\": 2 }");

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf(["meta/v.json"], files), Token);

        Assert.Contains("written by release-please", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    private static string RealManifest(int version, params string[] owned)
    {
        return "{\n  \"legislatorVersion\": " + version.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + ",\n  \"stacks\": [\"dotnet\"],\n  \"keep\": [],\n  \"ownedFiles\": ["
            + string.Join(", ", owned.Select(static path => "\"" + path + "\"")) + "]\n}\n";
    }

    [Fact]
    public async Task A_manifest_of_the_real_shape_raised_is_one_advisory_and_no_findingAsync()
    {
        Dictionary<string, string> files = Both(Empty(), LegislatorManifest, RealManifest(24, "AGENTS.md"), RealManifest(25, "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        Assert.Null(outcome.Problem);
        Assert.Empty(outcome.Findings);
        Assert.Equal("a legislator upgrade to 25 changes 1 owned file(s)", Assert.Single(outcome.Advisory).Message);
    }

    [Fact]
    public async Task A_manifest_of_the_real_shape_unchanged_gives_a_findingAsync()
    {
        Dictionary<string, string> files = Both(Empty(), LegislatorManifest, RealManifest(25, "AGENTS.md"), RealManifest(25, "AGENTS.md"));

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(Context([Modified("AGENTS.md")], files, releasePlease: false), Token);

        Assert.Null(outcome.Problem);
        Assert.Empty(outcome.Advisory);
        Assert.Equal("AGENTS.md", Assert.Single(outcome.Findings).Path);
    }

    [Fact]
    public async Task A_CRLF_base_against_an_LF_head_with_no_annotated_change_is_cleanAsync()
    {
        string lf = Project("0.30.1", "x");
        string crlf = lf.Replace("\n", "\r\n", StringComparison.Ordinal);

        RuleOutcome outcome = await new OwnedFilesRule().CheckAsync(ContextOf([Csproj], GenericFiles(crlf, lf)), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }
}
