using Sy11a.Gate;
using Sy11a.Gate.Settings;
using Sy11a.Git.Settings;

namespace Sy11a.Git.SmallTests.Settings;

/// <summary>
/// The <c>git</c> section of the settings file (0010 R-020): its keys, defaults, ranges and the automatic
/// <c>releasePlease</c> value, read from a temporary repository directory. The loader itself is covered in
/// <c>Sy11a.Gate.Tests</c>; these tests cover the declaration of the git section.
/// </summary>
public sealed class GitSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sy11a-git-settings-" + Guid.NewGuid().ToString("N"));

    public GitSettingsTests() => _ = Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string relativePath, string text)
    {
        string path = Path.Combine(_root, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private GitSettingsLoad LoadSection(string gitSection)
    {
        Write("sy11a-analyzers.json", "{ \"schemaVersion\": 1, \"git\": " + gitSection + " }");
        return GitSettings.Load(new DiskSettingsRepository(_root));
    }

    private static void AssertProblem(GitSettingsLoad load, string expectedKey)
    {
        ToolProblem problem = Assert.IsType<ToolProblem>(load.Problem);
        Assert.Equal("SY-SETTINGS", problem.Id);
        Assert.Contains(expectedKey, problem.Message, StringComparison.Ordinal);
        Assert.Null(load.Settings);
    }

    [Fact]
    public void Without_a_file_the_defaults_stand_and_release_please_is_false()
    {
        GitSettingsLoad load = GitSettings.Load(new DiskSettingsRepository(_root));

        Assert.Null(load.Problem);
        Assert.False(load.ReleasePlease);
        GateSettings settings = Assert.IsType<GateSettings>(load.Settings);
        Assert.Equal("conventional", settings.GetChoice("dialect"));
        Assert.False(settings.GetBool("squashOnly"));
        Assert.Empty(settings.GetStrings("splitCodeAndText.code"));
        Assert.Empty(settings.GetStrings("splitCodeAndText.text"));
        Assert.Empty(settings.GetStrings("localOnlyFiles"));
        Assert.Null(settings.GetBool("releasePlease"));
        Assert.Null(settings.GetPath("gateSignals.catalog"));
        Assert.Empty(settings.GetStrings("gateSignals.globalconfig"));
        Assert.Null(settings.GetPath("gateSignals.ruleKinds"));
        Assert.Equal(1_048_576, settings.GetInt("largeBlobBytes"));
        Assert.Empty(settings.Deviations);
    }

    [Theory]
    [InlineData(".release-please/config.json")]
    [InlineData("release-please-config.json")]
    public void A_release_please_config_makes_release_please_true(string configPath)
    {
        Write(configPath, "{}\n");

        GitSettingsLoad load = GitSettings.Load(new DiskSettingsRepository(_root));

        Assert.Null(load.Problem);
        Assert.True(load.ReleasePlease);
    }

    [Fact]
    public void Release_please_false_without_a_config_stays_false()
    {
        GitSettingsLoad load = LoadSection("{ \"releasePlease\": false }");

        Assert.Null(load.Problem);
        Assert.False(load.ReleasePlease);
    }

    [Fact]
    public void Release_please_true_without_a_config_is_true()
    {
        GitSettingsLoad load = LoadSection("{ \"releasePlease\": true }");

        Assert.Null(load.Problem);
        Assert.True(load.ReleasePlease);
    }

    [Theory]
    [InlineData(".release-please/config.json")]
    [InlineData("release-please-config.json")]
    public void Release_please_false_with_a_config_is_a_problem(string configPath)
    {
        Write(configPath, "{}\n");

        GitSettingsLoad load = LoadSection("{ \"releasePlease\": false }");

        AssertProblem(load, "git.releasePlease");
        Assert.False(load.ReleasePlease);
    }

    [Fact]
    public void Release_please_true_with_a_config_is_true()
    {
        Write(".release-please/config.json", "{}\n");

        GitSettingsLoad load = LoadSection("{ \"releasePlease\": true }");

        Assert.Null(load.Problem);
        Assert.True(load.ReleasePlease);
    }

    [Fact]
    public void Dialect_backlog_is_read_back()
    {
        GitSettingsLoad load = LoadSection("{ \"dialect\": \"backlog\" }");

        Assert.Null(load.Problem);
        Assert.Equal("backlog", Assert.IsType<GateSettings>(load.Settings).GetChoice("dialect"));
    }

    [Fact]
    public void Squash_only_true_is_read_back()
    {
        GitSettingsLoad load = LoadSection("{ \"squashOnly\": true }");

        Assert.Null(load.Problem);
        Assert.True(Assert.IsType<GateSettings>(load.Settings).GetBool("squashOnly"));
    }

    [Fact]
    public void Split_code_and_text_is_read_back()
    {
        GitSettingsLoad load = LoadSection("{ \"splitCodeAndText\": { \"code\": [\"src/**\"], \"text\": [\"docs/**\", \"*.md\"] } }");

        Assert.Null(load.Problem);
        GateSettings settings = Assert.IsType<GateSettings>(load.Settings);
        Assert.Equal(["src/**"], settings.GetStrings("splitCodeAndText.code"));
        Assert.Equal(["docs/**", "*.md"], settings.GetStrings("splitCodeAndText.text"));
    }

    [Fact]
    public void Local_only_files_are_read_back()
    {
        GitSettingsLoad load = LoadSection("{ \"localOnlyFiles\": [\"next-session.md\", \"notes/**\"] }");

        Assert.Null(load.Problem);
        Assert.Equal(["next-session.md", "notes/**"], Assert.IsType<GateSettings>(load.Settings).GetStrings("localOnlyFiles"));
    }

    [Theory]
    [InlineData("{}", "", "")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \".angular\", \"coverage-report\"] }", "", "dist,.angular,coverage-report")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \"\"] }", "git.generatedDirs: The entry 'generatedDirs[1]' must not be empty.", "")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \"a/b\"] }", "the setting 'git.generatedDirs' names 'a/b', which is not a directory name (R-020).", "")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \"a\\\\b\"] }", "the setting 'git.generatedDirs' names 'a\\b', which is not a directory name (R-020).", "")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \".\"] }", "the setting 'git.generatedDirs' names '.', which is not a directory name (R-020).", "")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \"..\"] }", "the setting 'git.generatedDirs' names '..', which is not a directory name (R-020).", "")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \" dist\"] }", "the setting 'git.generatedDirs' names ' dist', which is not a directory name (R-020).", "")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \"dist \"] }", "the setting 'git.generatedDirs' names 'dist ', which is not a directory name (R-020).", "")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \"*\"] }", "the setting 'git.generatedDirs' names '*', which is not a directory name (R-020).", "")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \"di?t\"] }", "the setting 'git.generatedDirs' names 'di?t', which is not a directory name (R-020).", "")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \"[d]ist\"] }", "the setting 'git.generatedDirs' names '[d]ist', which is not a directory name (R-020).", "")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \"{dist,out}\"] }", "the setting 'git.generatedDirs' names '{dist,out}', which is not a directory name (R-020).", "")]
    [InlineData("{ \"generatedDirs\": [\"dist\", \"!dist\"] }", "the setting 'git.generatedDirs' names '!dist', which is not a directory name (R-020).", "")]
    public void Generated_dirs_are_directory_names_added_to_the_set(string gitSection, string problem, string names)
    {
        GitSettingsLoad load = LoadSection(gitSection);

        Assert.Equal(problem.Length is 0 ? null : GitSettings.ProblemId, load.Problem?.Id);
        Assert.Contains(problem, load.Problem?.Message ?? string.Empty, StringComparison.Ordinal);
        IReadOnlyList<string> read = load.Settings?.GetStrings(GitSettings.GeneratedDirsKey) ?? [];
        Assert.Equal(names, string.Join(',', read));
    }

    [Theory]
    [InlineData("{ \"gateSignals\": { \"catalog\": \"catalog.md\", \"globalconfig\": [\"a.globalconfig\"] } }", "a.globalconfig", null)]
    [InlineData("{ \"gateSignals\": { \"catalog\": \"catalog.md\", \"globalconfig\": [] } }", "", null)]
    [InlineData("{ \"gateSignals\": { \"catalog\": \"catalog.md\", \"globalconfig\": [], \"ruleKinds\": \"policy/rule-kinds.json\" } }", "", "policy/rule-kinds.json")]
    public void Gate_signals_are_read_back_with_or_without_rule_kinds(string gitSection, string globalConfigs, string? ruleKinds)
    {
        Write("catalog.md", "catalog\n");
        Write("a.globalconfig", "x\n");
        Write("policy/rule-kinds.json", "[]\n");

        GitSettingsLoad load = LoadSection(gitSection);

        Assert.Null(load.Problem);
        GateSettings settings = Assert.IsType<GateSettings>(load.Settings);
        Assert.Equal(
            ("catalog.md", globalConfigs, ruleKinds),
            (settings.GetPath("gateSignals.catalog"), string.Join(',', settings.GetStrings("gateSignals.globalconfig")), settings.GetPath("gateSignals.ruleKinds")));
    }

    [Fact]
    public void A_rule_kinds_path_that_names_no_file_is_SY_SETTINGS_naming_the_key()
    {
        Write("catalog.md", "catalog\n");

        GitSettingsLoad load = LoadSection(
            "{ \"gateSignals\": { \"catalog\": \"catalog.md\", \"globalconfig\": [], \"ruleKinds\": \"missing/rule-kinds.json\" } }");

        AssertProblem(load, "git.gateSignals.ruleKinds");
    }

    [Theory]
    [InlineData("{ \"gateSignals\": { \"catalog\": \"catalog.md\", \"globalconfig\": [], \"ruleKinds\": 5 } }", "git.gateSignals.ruleKinds")]
    [InlineData("{ \"gateSignals\": { \"catalog\": \"catalog.md\", \"globalconfig\": [], \"ruleKinds\": [\"a.json\"] } }", "git.gateSignals.ruleKinds")]
    [InlineData("{ \"gateSignals\": { \"ruleKinds\": \"rule-kinds.json\" } }", "git.gateSignals")]
    public void An_invalid_rule_kinds_value_is_SY_SETTINGS(string gitSection, string expectedKey)
    {
        Write("catalog.md", "catalog\n");
        Write("rule-kinds.json", "[]\n");

        AssertProblem(LoadSection(gitSection), expectedKey);
    }

    [Fact]
    public void An_empty_rule_kinds_path_says_to_omit_the_key()
    {
        Write("catalog.md", "catalog\n");

        GitSettingsLoad load = LoadSection("{ \"gateSignals\": { \"catalog\": \"catalog.md\", \"globalconfig\": [], \"ruleKinds\": \"\" } }");

        AssertProblem(load, "git.gateSignals.ruleKinds");
        Assert.Contains("the path is empty; omit the key (the default applies)", load.Problem!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_catalog_path_is_empty_and_does_not_say_to_omit_the_key()
    {
        GitSettingsLoad load = LoadSection("{ \"gateSignals\": { \"catalog\": \"\", \"globalconfig\": [] } }");

        AssertProblem(load, "git.gateSignals.catalog");
        Assert.Contains("the path is empty", load.Problem!.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("omit the key", load.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rule_kinds_is_an_optional_member_of_gate_signals_and_catalog_and_globalconfig_are_not()
    {
        Assert.Contains("gateSignals.ruleKinds", GitSettings.Section.OptionalMembers, StringComparer.Ordinal);
        Assert.DoesNotContain("gateSignals.catalog", GitSettings.Section.OptionalMembers, StringComparer.Ordinal);
        Assert.DoesNotContain("gateSignals.globalconfig", GitSettings.Section.OptionalMembers, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(262_144)]
    [InlineData(2_097_152)]
    [InlineData(10_485_760)]
    public void Large_blob_bytes_in_range_is_read_back(int value)
    {
        GitSettingsLoad load = LoadSection("{ \"largeBlobBytes\": " + value.ToString(System.Globalization.CultureInfo.InvariantCulture) + " }");

        Assert.Null(load.Problem);
        Assert.Equal(value, Assert.IsType<GateSettings>(load.Settings).GetInt("largeBlobBytes"));
    }

    [Theory]
    [InlineData("{ \"dialect\": 1 }", "git.dialect")]
    [InlineData("{ \"dialect\": \"github\" }", "git.dialect")]
    [InlineData("{ \"squashOnly\": \"yes\" }", "git.squashOnly")]
    [InlineData("{ \"splitCodeAndText\": { \"code\": \"src/**\", \"text\": [] } }", "git.splitCodeAndText.code")]
    [InlineData("{ \"splitCodeAndText\": { \"code\": [\"src/**\"] } }", "git.splitCodeAndText")]
    [InlineData("{ \"splitCodeAndText\": { \"text\": [\"docs/**\"] } }", "git.splitCodeAndText")]
    [InlineData("{ \"localOnlyFiles\": \"a.md\" }", "git.localOnlyFiles")]
    [InlineData("{ \"localOnlyFiles\": [1] }", "git.localOnlyFiles")]
    [InlineData("{ \"generatedDirs\": \"dist\" }", "git.generatedDirs")]
    [InlineData("{ \"generatedDirs\": [1] }", "git.generatedDirs")]
    [InlineData("{ \"releasePlease\": \"auto\" }", "git.releasePlease")]
    [InlineData("{ \"gateSignals\": { \"catalog\": 5, \"globalconfig\": [] } }", "git.gateSignals.catalog")]
    [InlineData("{ \"gateSignals\": { \"catalog\": \"missing.md\", \"globalconfig\": [] } }", "git.gateSignals.catalog")]
    [InlineData("{ \"gateSignals\": { \"globalconfig\": [\"a.globalconfig\"] } }", "git.gateSignals")]
    [InlineData("{ \"largeBlobBytes\": \"big\" }", "git.largeBlobBytes")]
    [InlineData("{ \"largeBlobBytes\": 262143 }", "git.largeBlobBytes")]
    [InlineData("{ \"largeBlobBytes\": 10485761 }", "git.largeBlobBytes")]
    [InlineData("{ \"largeBlobBytes\": 1048576.5 }", "git.largeBlobBytes")]
    [InlineData("{ \"largeBlobBytes\": 0 }", "git.largeBlobBytes")]
    public void An_invalid_value_is_SY_SETTINGS(string gitSection, string expectedKey)
        => AssertProblem(LoadSection(gitSection), expectedKey);

    [Theory]
    [InlineData("typo")]
    [InlineData("squashonly")]
    [InlineData("largeBlobMegabytes")]
    public void An_unknown_key_is_SY_SETTINGS_naming_the_key(string key)
        => AssertProblem(LoadSection("{ \"" + key + "\": true }"), "git." + key);

    [Fact]
    public void A_changed_value_appears_as_a_deviation_with_its_header_line()
    {
        GitSettingsLoad load = LoadSection("{ \"largeBlobBytes\": 2097152 }");

        Assert.Null(load.Problem);
        ReportSetting deviation = Assert.Single(Assert.IsType<GateSettings>(load.Settings).Deviations);
        Assert.Equal("git.largeBlobBytes", deviation.Key);
        Assert.Equal("1048576", deviation.Default);
        Assert.Equal("2097152", deviation.Value);
        Assert.Equal("large blob 1048576 → 2097152 bytes", deviation.HeaderLine);
        Assert.Equal("10485760", deviation.Ceiling);
    }

    [Fact]
    public void Deviations_stand_in_declaration_order_with_a_header_line_each()
    {
        GitSettingsLoad load = LoadSection("{ \"largeBlobBytes\": 2097152, \"squashOnly\": true, \"dialect\": \"backlog\" }");

        Assert.Null(load.Problem);
        IReadOnlyList<ReportSetting> deviations = Assert.IsType<GateSettings>(load.Settings).Deviations;
        Assert.Equal(
            ["dialect conventional → backlog", "squash only false → true", "large blob 1048576 → 2097152 bytes"],
            deviations.Select(static d => d.HeaderLine),
            StringComparer.Ordinal);
    }

    [Fact]
    public void Defaults_in_the_file_give_no_deviation()
    {
        GitSettingsLoad load = LoadSection("{ \"dialect\": \"conventional\", \"squashOnly\": false, \"largeBlobBytes\": 1048576, \"localOnlyFiles\": [] }");

        Assert.Null(load.Problem);
        Assert.Empty(Assert.IsType<GateSettings>(load.Settings).Deviations);
    }

    [Fact]
    public void Release_please_false_is_a_deviation_from_the_auto_default()
    {
        GitSettingsLoad load = LoadSection("{ \"releasePlease\": false }");

        ReportSetting deviation = Assert.Single(Assert.IsType<GateSettings>(load.Settings).Deviations);
        Assert.Equal("git.releasePlease", deviation.Key);
        Assert.Equal("release please auto → false", deviation.HeaderLine);
    }

    [Theory]
    [InlineData("{ \"splitCodeAndText\": { \"code\": [], \"text\": [\"docs/**\"] } }", "git.splitCodeAndText.code")]
    [InlineData("{ \"splitCodeAndText\": { \"code\": [\"src/**\"], \"text\": [] } }", "git.splitCodeAndText.text")]
    [InlineData("{ \"splitCodeAndText\": { \"code\": [], \"text\": [] } }", "git.splitCodeAndText.code")]
    public void An_empty_split_code_or_text_list_is_SY_SETTINGS_naming_the_key_path(string gitSection, string expectedKey)
    {
        GitSettingsLoad load = LoadSection(gitSection);

        AssertProblem(load, expectedKey);
        Assert.Contains("empty list", load.Problem!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_globalconfig_path_that_names_no_file_is_SY_SETTINGS_naming_the_key_path_and_the_path()
    {
        Write("catalog.md", "catalog\n");
        Write("a.globalconfig", "x\n");

        GitSettingsLoad load = LoadSection(
            "{ \"gateSignals\": { \"catalog\": \"catalog.md\", \"globalconfig\": [\"a.globalconfig\", \"gone.globalconfig\"] } }");

        AssertProblem(load, "git.gateSignals.globalconfig");
        Assert.Contains("'gone.globalconfig'", load.Problem!.Message, StringComparison.Ordinal);
        Assert.Null(load.Settings);
    }

    [Fact]
    public void A_load_is_either_settings_or_a_problem_never_both_and_never_neither()
    {
        GitSettingsLoad good = LoadSection("{ \"squashOnly\": true }");
        GitSettingsLoad bad = LoadSection("{ \"typo\": true }");

        Assert.True(good.Succeeded(out GateSettings? settings, out ToolProblem? noProblem));
        Assert.NotNull(settings);
        Assert.Null(noProblem);
        Assert.False(bad.Succeeded(out GateSettings? noSettings, out ToolProblem? problem));
        Assert.Null(noSettings);
        Assert.NotNull(problem);
    }

    [Fact]
    public void Release_please_true_is_a_deviation_from_the_auto_default()
    {
        GitSettingsLoad load = LoadSection("{ \"releasePlease\": true }");

        ReportSetting deviation = Assert.Single(Assert.IsType<GateSettings>(load.Settings).Deviations);
        Assert.Equal("release please auto → true", deviation.HeaderLine);
    }
}
