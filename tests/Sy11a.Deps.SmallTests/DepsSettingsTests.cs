using Sy11a.Deps.Cli;
using Sy11a.Gate;
using Sy11a.Gate.Settings;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The 'deps' section of the settings file (0011, plan ruling "Excluded projects"): the exclude globs, the deviations a
/// report header shows, and the problems that end the run as SY-SETTINGS. The view of the repository is in memory.
/// </summary>
public sealed class DepsSettingsTests
{
    private sealed class FakeRepository(string? text) : ISettingsRepository
    {
        public string? ReadSettingsFile() => text;

        public bool Exists(string repositoryPath) => false;
    }

    private static DepsSettingsLoad Load(string? text) => DepsSettings.Load(new FakeRepository(text));

    private static string FileWith(string deps) => "{\"schemaVersion\":1,\"deps\":" + deps + "}";

    [Fact]
    public void No_file_gives_the_defaults_an_empty_exclude_list_and_no_deviation()
    {
        DepsSettingsLoad load = Load(text: null);

        Assert.Null(load.Problem);
        Assert.Empty(load.ExcludeProjects);
        Assert.Empty(load.Settings!.Deviations);
    }

    [Fact]
    public void A_file_without_the_deps_section_gives_the_defaults()
    {
        DepsSettingsLoad load = Load("{\"schemaVersion\":1}");

        Assert.Null(load.Problem);
        Assert.Empty(load.ExcludeProjects);
    }

    [Fact]
    public void The_exclude_globs_are_read_in_the_order_of_the_file()
    {
        DepsSettingsLoad load = Load(FileWith("{\"tfm\":{\"excludeProjects\":[\"tests/**/fixtures/**\",\"samples/*.csproj\"]}}"));

        Assert.Null(load.Problem);
        Assert.Equal(["tests/**/fixtures/**", "samples/*.csproj"], load.ExcludeProjects);
    }

    [Fact]
    public void A_non_empty_list_is_a_deviation_with_the_header_line()
    {
        DepsSettingsLoad load = Load(FileWith("{\"tfm\":{\"excludeProjects\":[\"tests/**/fixtures/**\"]}}"));

        ReportSetting setting = Assert.Single(load.Settings!.Deviations);

        Assert.Equal("deps.tfm.excludeProjects", setting.Key);
        Assert.Equal("[]", setting.Default);
        Assert.Equal("[tests/**/fixtures/**]", setting.Value);
        Assert.Equal("tfm exclude projects [] → [tests/**/fixtures/**]", setting.HeaderLine);
        Assert.Null(setting.Ceiling);
    }

    [Fact]
    public void An_empty_list_is_the_default_and_no_deviation()
    {
        DepsSettingsLoad load = Load(FileWith("{\"tfm\":{\"excludeProjects\":[]}}"));

        Assert.Null(load.Problem);
        Assert.Empty(load.ExcludeProjects);
        Assert.Empty(load.Settings!.Deviations);
    }

    [Fact]
    public void An_unknown_key_in_the_tfm_object_is_a_problem_naming_the_key()
    {
        DepsSettingsLoad load = Load(FileWith("{\"tfm\":{\"excludeProjects\":[],\"bogus\":1}}"));

        Assert.Equal("SY-SETTINGS", load.Problem?.Id);
        Assert.Contains("The key 'tfm.bogus' is unknown.", load.Problem!.Message, StringComparison.Ordinal);
        Assert.Null(load.Settings);
        Assert.Empty(load.ExcludeProjects);
    }

    [Fact]
    public void An_unknown_key_in_the_deps_section_is_a_problem()
    {
        DepsSettingsLoad load = Load(FileWith("{\"bogus\":1}"));

        Assert.Contains("The key 'bogus' is unknown.", load.Problem!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dotted_key_is_a_problem_and_not_an_alias()
    {
        DepsSettingsLoad load = Load(FileWith("{\"tfm.excludeProjects\":[\"x\"]}"));

        Assert.Contains("must be written as nested objects", load.Problem!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_exclude_list_that_is_not_a_list_of_strings_is_a_problem()
    {
        Assert.NotNull(Load(FileWith("{\"tfm\":{\"excludeProjects\":\"tests/**\"}}")).Problem);
        Assert.NotNull(Load(FileWith("{\"tfm\":{\"excludeProjects\":[1]}}")).Problem);
    }

    [Fact]
    public void The_tfm_object_is_given_whole_or_not_at_all()
    {
        DepsSettingsLoad load = Load(FileWith("{\"tfm\":{}}"));

        Assert.NotNull(load.Problem);
    }

    [Fact]
    public void A_deps_section_that_is_not_an_object_is_a_problem()
    {
        DepsSettingsLoad load = Load(FileWith("[]"));

        Assert.Contains("The section 'deps' must be an object.", load.Problem!.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"schemaVersion\":1,")]
    [InlineData("not json")]
    [InlineData("{\"schemaVersion\":2}")]
    [InlineData("{\"deps\":{}}")]
    [InlineData("{\"schemaVersion\":1,\"nosuchsection\":{}}")]
    public void A_file_that_is_not_a_valid_settings_file_is_a_problem(string text)
    {
        DepsSettingsLoad load = Load(text);

        Assert.Equal("SY-SETTINGS", load.Problem?.Id);
    }

    [Fact]
    public void A_file_with_several_problems_names_them_all_in_one_message()
    {
        DepsSettingsLoad load = Load(FileWith("{\"tfm\":{\"excludeProjects\":[],\"a\":1,\"b\":2}}"));

        Assert.Contains("The key 'tfm.a' is unknown.", load.Problem!.Message, StringComparison.Ordinal);
        Assert.Contains("The key 'tfm.b' is unknown.", load.Problem.Message, StringComparison.Ordinal);
        Assert.Contains("; ", load.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Failed_is_a_problem_with_the_given_message_and_no_settings()
    {
        DepsSettingsLoad load = DepsSettings.Failed("the settings of the head commit could not be read: x");

        Assert.Equal("SY-SETTINGS", load.Problem?.Id);
        Assert.Equal("the settings of the head commit could not be read: x", load.Problem!.Message);
        Assert.Null(load.Settings);
        Assert.Empty(load.ExcludeProjects);
    }

    [Fact]
    public void The_problem_id_and_the_keys_are_the_documented_ones()
    {
        Assert.Equal("SY-SETTINGS", DepsSettings.ProblemId);
        Assert.Equal("deps", DepsSettings.SectionName);
        Assert.Equal("tfm.excludeProjects", DepsSettings.TfmExcludeProjectsKey);
    }
}
