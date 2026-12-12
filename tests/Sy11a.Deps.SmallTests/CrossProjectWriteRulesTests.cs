using System.Collections;
using System.Reflection;
using Sy11a.Deps.Inputs;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The crossing-task contract (<c>CrossProjectWriteRules</c>, issue #993) at the unit level: no git, no MSBuild evaluation.
/// <para>
/// <c>ListsClean</c> and <c>ExpansionOf</c> are private, so they are driven through the public seam that reaches them,
/// <c>ExemptsAsync</c>. What would need git — the flattened evaluated file set of the project, the carrying project's
/// singular/plural answer, a target's declared monikers — is the rules' own run-wide cache; the rows put the answer git
/// and the file walks would have computed in that cache (the place <c>EvaluatedFileCheckTests</c> fills for the blob
/// reads), so no process starts and each row states the set it judges. The walks that compute those answers are the
/// integration tier's.
/// </para>
/// </summary>
public sealed class CrossProjectWriteRulesTests : IDisposable
{
    // The blobs every row's rules read from: owned by the test instance, so they live until the row's last read and are
    // disposed after it (xUnit disposes the instance once the row has finished).
    private readonly List<HeadProjects.HeadBlobs> _blobs = [];

    private const string Project = "src/a/a.csproj";

    private const string TargetB = "src/b/b.csproj";

    private const string TargetC = "src/c/c.csproj";

    private const string ReachB = "../b/b.csproj";

    private const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Instance;

    private static readonly Type _rulesType = typeof(CrossProjectWriteRules);

    private static readonly Type _setType = _rulesType.GetNestedType("ProjectSet", BindingFlags.NonPublic)!;

    private static readonly Type _documentType = _rulesType.GetNestedType("SetDocument", BindingFlags.NonPublic)!;

    private static readonly Type _sideType = _rulesType.GetNestedType("SetSide", BindingFlags.NonPublic)!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static GitTreeEntry Blob(string path)
        => new("100644", GitTreeEntryType.Blob, "0123456789abcdef0123456789abcdef01234567", 10, path);

    private static MsBuildProperty Prop(string name, string value, string path = Project, bool conditioned = false)
        => new(name, value, path, 1, conditioned, 0);

    private static MsBuildDocument Document(
        IReadOnlyList<MsBuildProperty>? properties = null,
        IReadOnlyList<MsBuildProperty>? targetProperties = null)
        => new([], [], properties ?? [], [], [], [], [], [], targetProperties ?? [], [], [], []);

    private static MsBuildDocument Defines(params MsBuildProperty[] properties) => Document(properties);

    private static MsBuildCrossProjectWrite Write(
        string? projects = ReachB,
        string? properties = null,
        string? additional = null,
        string? remove = null,
        string? globalsToRemove = null,
        string? moniker = null,
        bool separators = false,
        bool duplicates = false,
        string path = Project)
        => new("MSBuild", moniker, projects, path, 1, 0, properties, additional, remove, globalsToRemove, separators, duplicates);

    /// <summary>
    /// The rules of one head of four projects (<c>src/a</c> the carrying one), with the caches git would have filled: the
    /// carrier declares through the singular, <c>src/b</c> declares <c>net8.0</c> and <c>net9.0</c>, <c>src/c</c> only
    /// <c>net8.0</c>, and the set of the carrying project is the one the row names (by default one that defines nothing).
    /// </summary>
    private CrossProjectWriteRules Rules(
        (string Side, MsBuildDocument Document)[]? documents = null,
        string[]? switchNames = null,
        bool refused = false,
        bool? singular = true)
    {
        HeadTree tree = new([Blob(Project), Blob(TargetB), Blob(TargetC), Blob("src/Directory.Build.props")]);
        HeadProjects.HeadBlobs blobs = new(Path.Combine(Path.GetTempPath(), "sy11a-deps-small-tests"), tree);
        _blobs.Add(blobs);
        CrossProjectWriteRules rules = new(tree, blobs);

        Array entries = Array.CreateInstance(_documentType, documents?.Length ?? 0);
        for (int at = 0; at < entries.Length; at++)
        {
            (string side, MsBuildDocument document) = documents![at];
            entries.SetValue(Activator.CreateInstance(_documentType, document, Enum.Parse(_sideType, side)), at);
        }

        HashSet<string> switches = [with(StringComparer.OrdinalIgnoreCase)];
        if (switchNames is not null)
        {
            switches.UnionWith(switchNames);
        }

        Field(rules, "_sets")[Project] = Activator.CreateInstance(_setType, entries, switches, refused);
        Field(rules, "_carriers")[Project] = singular;
        Field(rules, "_declared")[TargetB] = (IReadOnlyList<string>)["net8.0", "net9.0"];
        Field(rules, "_declared")[TargetC] = (IReadOnlyList<string>)["net8.0"];
        return rules;
    }

    public void Dispose()
    {
        foreach (HeadProjects.HeadBlobs blobs in _blobs)
        {
            blobs.Dispose();
        }
    }

    private static IDictionary Field(CrossProjectWriteRules rules, string name)
        => (IDictionary)_rulesType.GetField(name, Fields)!.GetValue(rules)!;

    /// <summary>
    /// The framework-silent write whose entry list is <c>$(X)</c>: the rows of the expansion ask whether the whole write is
    /// clean under the rules of <see cref="Expansion"/>.
    /// </summary>
    private static MsBuildCrossProjectWrite WriteOfX => Write("$(X)");

    /// <summary>
    /// The rules whose carrying set holds the given documents, for the expansion of <c>$(X)</c>.
    /// </summary>
    private CrossProjectWriteRules Expansion(params (string Side, MsBuildDocument Document)[] documents) => Rules(documents);

    // ---- ExemptsAsync: the early refusals

    [Fact]
    public async Task A_write_without_a_Projects_value_names_nothing_and_refusesAsync()
        => Assert.False(await Rules().ExemptsAsync(Project, Write(projects: null), Token));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_write_with_separators_or_a_doubled_parameter_refusesAsync(bool separators, bool duplicates)
        => Assert.False(await Rules().ExemptsAsync(Project, Write(separators: separators, duplicates: duplicates), Token));

    [Theory]
    [InlineData("%41", null, null, null)]
    [InlineData(ReachB, "Configuration=%41", null, null)]
    [InlineData(ReachB, null, "Configuration%41", null)]
    [InlineData(ReachB, null, null, "Platform=%4a")]
    public async Task A_percent_escape_in_a_list_refusesAsync(string projects, string? properties, string? remove, string? additional)
        => Assert.False(await Rules().ExemptsAsync(Project, Write(projects, properties: properties, additional: additional, remove: remove), Token));

    [Fact]
    public async Task A_name_outside_the_allowlist_refuses_the_whole_writeAsync()
        => Assert.False(await Rules().ExemptsAsync(Project, Write(properties: "Configuration=Release;Other=1"), Token));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_framework_pair_without_a_written_moniker_refusesAsync(string? moniker)
        => Assert.False(await Rules().ExemptsAsync(Project, Write(properties: "TargetFramework=net8.0", moniker: moniker), Token));

    // ---- ExemptsAsync: the framework-silent arms (ruling 1059 F)

    [Fact]
    public async Task A_silent_write_of_a_singular_carrier_is_cleanAsync()
        => Assert.True(await Rules(singular: true).ExemptsAsync(Project, Write(), Token));

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task A_silent_write_of_a_plural_or_unreadable_carrier_refusesAsync(bool? singular)
        => Assert.False(await Rules(singular: singular).ExemptsAsync(Project, Write(), Token));

    [Theory]
    [InlineData("TargetFramework", null)]
    [InlineData(" targetframework ", null)]
    [InlineData("Configuration;TargetFramework", null)]
    [InlineData(null, "TargetFramework")]
    [InlineData("Platform", "TargetFramework")]
    public async Task A_silent_write_that_removes_the_singular_is_clean_whatever_the_carrierAsync(string? remove, string? globalsToRemove)
        => Assert.True(await Rules(singular: false).ExemptsAsync(Project, Write(remove: remove, globalsToRemove: globalsToRemove), Token));

    [Theory]
    [InlineData("TargetFrameworks", null)]
    [InlineData(null, "TargetFrameworks")]
    [InlineData("Configuration", "Platform")]
    [InlineData("", "")]
    public async Task A_silent_write_that_removes_no_singular_leaves_the_carrier_decidingAsync(string? remove, string? globalsToRemove)
    {
        Assert.False(await Rules(singular: false).ExemptsAsync(Project, Write(remove: remove, globalsToRemove: globalsToRemove), Token));
        Assert.True(await Rules(singular: true).ExemptsAsync(Project, Write(remove: remove, globalsToRemove: globalsToRemove), Token));
    }

    [Fact]
    public async Task A_framework_naming_write_asks_the_targets_not_the_carrierAsync()
    {
        MsBuildCrossProjectWrite write = Write(properties: "TargetFramework=net9.0", moniker: " net9.0 ");

        Assert.True(await Rules(singular: false).ExemptsAsync(Project, write, Token));
        Assert.False(await Rules().ExemptsAsync(Project, write with { Projects = "../c/c.csproj" }, Token));
        Assert.False(await Rules().ExemptsAsync(Project, write with { Projects = "../b/b.csproj;../c/c.csproj" }, Token));
    }

    [Fact]
    public async Task A_target_with_no_declaration_refuses_the_framework_writeAsync()
    {
        CrossProjectWriteRules rules = Rules();
        Field(rules, "_declared")[TargetB] = null;

        Assert.False(await rules.ExemptsAsync(Project, Write(properties: "TargetFramework=net8.0", moniker: "net8.0"), Token));
    }

    // ---- ListsClean: the four lists

    [Theory]
    [InlineData("Configuration=Release;Platform=x64")]
    [InlineData("configuration=Release; PLATFORM = x64 ")]
    [InlineData("Configuration")]
    [InlineData(";;Configuration=Release;;")]
    [InlineData(" ; ")]
    [InlineData("")]
    public async Task The_pair_lists_admit_configuration_and_platform_only_after_the_trim_and_the_skipsAsync(string list)
    {
        Assert.True(await Rules().ExemptsAsync(Project, Write(properties: list), Token));
        Assert.True(await Rules().ExemptsAsync(Project, Write(additional: list), Token));
    }

    [Theory]
    [InlineData("Other=1")]
    [InlineData("Configuration=Release;Other")]
    [InlineData("SolutionDir=x")]
    [InlineData("BuildingSolutionFile=x")]
    public async Task The_pair_lists_refuse_any_other_nameAsync(string list)
    {
        Assert.False(await Rules().ExemptsAsync(Project, Write(properties: list), Token));
        Assert.False(await Rules().ExemptsAsync(Project, Write(additional: list), Token));
    }

    [Fact]
    public async Task A_pair_with_an_empty_name_names_nothing_and_is_skippedAsync()
        => Assert.True(await Rules().ExemptsAsync(Project, Write(properties: "=Release"), Token));

    [Theory]
    [InlineData("Configuration")]
    [InlineData("Platform")]
    [InlineData("TargetFramework")]
    [InlineData("TargetFrameworks")]
    [InlineData("BuildingSolutionFile")]
    [InlineData("CurrentSolutionConfigurationContents")]
    [InlineData("SolutionDir")]
    [InlineData("SolutionPath")]
    [InlineData("SolutionName")]
    [InlineData("SolutionFileName")]
    [InlineData("SolutionExt")]
    [InlineData("solutionext ; SOLUTIONNAME")]
    public async Task The_name_lists_admit_the_nine_removable_namesAsync(string list)
    {
        Assert.True(await Rules().ExemptsAsync(Project, Write(remove: list), Token));
        Assert.True(await Rules().ExemptsAsync(Project, Write(globalsToRemove: list), Token));
    }

    [Theory]
    [InlineData("Other")]
    [InlineData("Configuration=Release")]
    [InlineData("TargetFramework=net8.0")]
    [InlineData("SolutionDir;Other")]
    public async Task The_name_lists_read_a_segment_whole_and_refuse_any_other_nameAsync(string list)
    {
        Assert.False(await Rules().ExemptsAsync(Project, Write(remove: list), Token));
        Assert.False(await Rules().ExemptsAsync(Project, Write(globalsToRemove: list), Token));
    }

    [Theory]
    [InlineData("$(X)")]
    [InlineData("Configuration=$(X)")]
    [InlineData("@(Item)")]
    [InlineData("Platform=%(Meta)")]
    public async Task An_expansion_token_in_any_of_the_four_lists_refusesAsync(string list)
    {
        Assert.False(await Rules().ExemptsAsync(Project, Write(properties: list), Token));
        Assert.False(await Rules().ExemptsAsync(Project, Write(additional: list), Token));
        Assert.False(await Rules().ExemptsAsync(Project, Write(remove: list), Token));
        Assert.False(await Rules().ExemptsAsync(Project, Write(globalsToRemove: list), Token));
    }

    [Fact]
    public async Task A_bad_name_in_a_later_list_refuses_after_clean_earlier_onesAsync()
    {
        Assert.False(await Rules().ExemptsAsync(Project, Write(
            properties: "Configuration=Release",
            additional: "Platform=x64",
            remove: "TargetFramework",
            globalsToRemove: "Other"), Token));
    }

    // ---- ListsClean: the framework spellings in the pair lists

    [Theory]
    [InlineData("TargetFramework=net8.0")]
    [InlineData("targetframeworks=net8.0")]
    [InlineData("Configuration=Release;TargetFramework=net8.0")]
    public async Task A_framework_pair_in_either_pair_list_hands_the_write_to_the_moniker_armAsync(string list)
    {
        Assert.True(await Rules(singular: false).ExemptsAsync(Project, Write(properties: list, moniker: "net8.0"), Token));
        Assert.True(await Rules(singular: false).ExemptsAsync(Project, Write(additional: list, moniker: "net8.0"), Token));
        Assert.False(await Rules(singular: false).ExemptsAsync(Project, Write(properties: list, moniker: "net7.0"), Token));
    }

    [Fact]
    public async Task A_framework_pair_beside_a_foreign_name_refusesAsync()
        => Assert.False(await Rules().ExemptsAsync(Project, Write(properties: "TargetFramework=net8.0;Other=1", moniker: "net8.0"), Token));

    [Fact]
    public async Task A_framework_name_in_a_name_list_is_no_pair_and_the_write_stays_silentAsync()
    {
        MsBuildCrossProjectWrite write = Write(remove: "TargetFrameworks", moniker: "net7.0");

        Assert.True(await Rules(singular: true).ExemptsAsync(Project, write, Token));
        Assert.False(await Rules(singular: false).ExemptsAsync(Project, write, Token));
    }

    // ---- ExpansionOf: the entry kinds

    [Fact]
    public async Task A_literal_entry_never_asks_the_name_lookupAsync()
        => Assert.True(await Rules(refused: true).ExemptsAsync(Project, Write(ReachB), Token));

    [Theory]
    [InlineData("$(X")]
    [InlineData("$()")]
    [InlineData("$(a b)")]
    [InlineData("$([MSBuild]::X())")]
    [InlineData("$(X)x")]
    public async Task A_reference_that_is_not_one_plain_name_is_no_expansion_and_refusesAsync(string entry)
        => Assert.False(await Rules([("Project", Defines(Prop("X", ReachB)))]).ExemptsAsync(Project, Write(entry), Token));

    [Fact]
    public async Task A_name_with_the_plain_name_characters_expandsAsync()
    {
        CrossProjectWriteRules rules = Rules([("Project", Defines(Prop("A_b.c-1", ReachB)))]);

        Assert.True(await rules.ExemptsAsync(Project, Write("$(A_b.c-1)"), Token));
        Assert.True(await rules.ExemptsAsync(Project, Write(" $(a_B.C-1) "), Token));
    }

    [Fact]
    public async Task A_reference_beside_a_literal_entry_expands_and_both_must_holdAsync()
    {
        CrossProjectWriteRules rules = Rules([("Project", Defines(Prop("X", "../c/c.csproj")))]);

        Assert.True(await rules.ExemptsAsync(Project, Write("../b/b.csproj;$(X)"), Token));
        Assert.False(await rules.ExemptsAsync(Project, Write("$(X);../missing/m.csproj"), Token));
        Assert.False(await rules.ExemptsAsync(Project, Write("$(X);"), Token));
    }

    // ---- ExpansionOf: the refusals before the ranking

    [Fact]
    public async Task A_refused_set_answers_no_expansionAsync()
        => Assert.False(await Rules([("Project", Defines(Prop("X", ReachB)))], refused: true).ExemptsAsync(Project, Write("$(X)"), Token));

    [Theory]
    [InlineData("X")]
    [InlineData("x")]
    public async Task A_name_a_response_file_switch_sets_answers_no_expansionAsync(string switchName)
        => Assert.False(await Rules([("Project", Defines(Prop("X", ReachB)))], [switchName]).ExemptsAsync(Project, Write("$(X)"), Token));

    [Fact]
    public async Task A_switch_of_another_name_leaves_the_lookup_openAsync()
        => Assert.True(await Rules([("Project", Defines(Prop("X", ReachB)))], ["Y"]).ExemptsAsync(Project, Write("$(X)"), Token));

    [Fact]
    public async Task A_name_the_set_defines_nowhere_answers_no_expansionAsync()
    {
        Assert.False(await Expansion().ExemptsAsync(Project, WriteOfX, Token));
        Assert.False(await Expansion(("Project", Defines(Prop("Y", ReachB)))).ExemptsAsync(Project, WriteOfX, Token));
    }

    // ---- ExpansionOf: the tier ranking (props < project < targets; unranked refuses)

    [Fact]
    public async Task The_project_side_decides_over_the_props_side_wherever_the_set_lists_itAsync()
    {
        MsBuildDocument props = Defines(Prop("X", "../missing/m.csproj", "Directory.Build.props"));
        MsBuildDocument project = Defines(Prop("X", ReachB));

        Assert.True(await Expansion(("Props", props), ("Project", project)).ExemptsAsync(Project, WriteOfX, Token));
        Assert.True(await Expansion(("Project", project), ("Props", props)).ExemptsAsync(Project, WriteOfX, Token));
    }

    [Fact]
    public async Task The_targets_side_decides_over_the_project_sideAsync()
    {
        MsBuildDocument project = Defines(Prop("X", ReachB));
        MsBuildDocument targets = Defines(Prop("X", "../missing/m.csproj", "Directory.Build.targets"));

        Assert.False(await Expansion(("Project", project), ("Targets", targets)).ExemptsAsync(Project, WriteOfX, Token));
        Assert.True(await Expansion(("Targets", Defines(Prop("X", ReachB, "Directory.Build.targets"))), ("Project", Defines(Prop("X", "../missing/m.csproj")))).ExemptsAsync(Project, WriteOfX, Token));
    }

    [Fact]
    public async Task The_later_definition_of_one_side_winsAsync()
    {
        Assert.True(await Expansion(("Project", Defines(Prop("X", "../missing/m.csproj"), Prop("X", ReachB)))).ExemptsAsync(Project, WriteOfX, Token));
        Assert.False(await Expansion(("Project", Defines(Prop("X", ReachB), Prop("X", "../missing/m.csproj")))).ExemptsAsync(Project, WriteOfX, Token));
        Assert.True(await Expansion(
            ("Props", Defines(Prop("X", "../missing/m.csproj"))),
            ("Props", Defines(Prop("X", ReachB)))).ExemptsAsync(Project, WriteOfX, Token));
    }

    [Fact]
    public async Task A_definition_in_an_unranked_document_refuses_wherever_it_standsAsync()
    {
        MsBuildDocument user = Defines(Prop("X", ReachB, "src/a/a.csproj.user"));
        MsBuildDocument project = Defines(Prop("X", ReachB));

        Assert.False(await Expansion(("Unranked", user)).ExemptsAsync(Project, WriteOfX, Token));
        Assert.False(await Expansion(("Project", project), ("Unranked", user)).ExemptsAsync(Project, WriteOfX, Token));
        Assert.False(await Expansion(("Unranked", user), ("Project", project)).ExemptsAsync(Project, WriteOfX, Token));
    }

    [Fact]
    public async Task An_unranked_document_that_does_not_define_the_name_changes_nothingAsync()
        => Assert.True(await Expansion(("Unranked", Defines(Prop("Y", "z"))), ("Project", Defines(Prop("X", ReachB)))).ExemptsAsync(Project, WriteOfX, Token));

    // ---- ExpansionOf: the conditioned and the plain winner

    [Fact]
    public async Task A_conditioned_last_definition_is_the_winner_and_refusesAsync()
    {
        Assert.False(await Expansion(("Project", Defines(Prop("X", ReachB, conditioned: true)))).ExemptsAsync(Project, WriteOfX, Token));
        Assert.False(await Expansion(("Project", Defines(Prop("X", ReachB), Prop("X", ReachB, conditioned: true)))).ExemptsAsync(Project, WriteOfX, Token));
        Assert.False(await Expansion(("Project", Defines(Prop("X", ReachB))), ("Targets", Defines(Prop("X", ReachB, conditioned: true)))).ExemptsAsync(Project, WriteOfX, Token));
    }

    [Fact]
    public async Task A_conditioned_definition_a_later_plain_one_overrides_is_deadAsync()
    {
        Assert.True(await Expansion(("Project", Defines(Prop("X", "../missing/m.csproj", conditioned: true), Prop("X", ReachB)))).ExemptsAsync(Project, WriteOfX, Token));
        Assert.True(await Expansion(
            ("Props", Defines(Prop("X", "../missing/m.csproj", conditioned: true))),
            ("Project", Defines(Prop("X", ReachB)))).ExemptsAsync(Project, WriteOfX, Token));
        Assert.True(await Expansion(
            ("Project", Defines(Prop("X", ReachB))),
            ("Props", Defines(Prop("X", "../missing/m.csproj", conditioned: true)))).ExemptsAsync(Project, WriteOfX, Token));
    }

    // ---- ExpansionOf: the definitions under a Target

    [Fact]
    public async Task A_definition_under_a_target_refuses_whatever_its_orderAsync()
    {
        MsBuildDocument defined = Document(properties: [Prop("X", ReachB)], targetProperties: [Prop("x", "late")]);

        Assert.False(await Expansion(("Project", defined)).ExemptsAsync(Project, WriteOfX, Token));
        Assert.False(await Expansion(("Project", Defines(Prop("X", ReachB))), ("Targets", Document(targetProperties: [Prop("X", "late")]))).ExemptsAsync(Project, WriteOfX, Token));
    }

    [Fact]
    public async Task A_target_definition_of_another_name_changes_nothingAsync()
        => Assert.True(await Expansion(("Project", Document([Prop("X", ReachB)], [Prop("Y", "late")]))).ExemptsAsync(Project, WriteOfX, Token));

    // ---- ExpansionOf: the pieces of the winning value

    [Theory]
    [InlineData("../b/b.csproj", true)]
    [InlineData("../b/b.csproj;../c/c.csproj", true)]
    [InlineData(" ../b/b.csproj ; ../c/c.csproj ", true)]
    [InlineData("../b/b.csproj;", false)]
    [InlineData(";../b/b.csproj", false)]
    [InlineData("", false)]
    [InlineData("../b/b.csproj;../missing/m.csproj", false)]
    [InlineData("../b/b.csproj;$(Y)", false)]
    [InlineData("$(Y)", false)]
    [InlineData("../b/b.csproj;@(Items)", false)]
    [InlineData("../b/b.csproj;%(Meta)", false)]
    [InlineData("../b/b%41.csproj", false)]
    [InlineData("../b/*.csproj", false)]
    public async Task The_value_splits_on_semicolons_and_every_piece_must_name_a_tracked_projectAsync(string value, bool expected)
        => Assert.Equal(expected, await Expansion(("Project", Defines(Prop("X", value)))).ExemptsAsync(Project, WriteOfX, Token));

    [Fact]
    public async Task A_piece_anchored_to_the_token_resolves_against_the_defining_fileAsync()
    {
        const string Anchored = "$(MSBuildThisFileDirectory)b/b.csproj";

        Assert.True(await Expansion(("Props", Defines(Prop("X", Anchored, "src/Directory.Build.props")))).ExemptsAsync(Project, WriteOfX, Token));
        Assert.True(await Expansion(("Props", Defines(Prop("X", "$(MSBuildThisFileDirectory)/b/b.csproj", "src/Directory.Build.props")))).ExemptsAsync(Project, WriteOfX, Token));
        Assert.False(await Expansion(("Props", Defines(Prop("X", Anchored, "other/Directory.Build.props")))).ExemptsAsync(Project, WriteOfX, Token));
        Assert.False(await Expansion(("Props", Defines(Prop("X", "$(MSBuildThisFileDirectory)$(Y)/b.csproj", "src/Directory.Build.props")))).ExemptsAsync(Project, WriteOfX, Token));
    }

    [Fact]
    public async Task A_bare_piece_resolves_against_the_project_not_the_defining_fileAsync()
        => Assert.True(await Expansion(("Props", Defines(Prop("X", ReachB, "elsewhere/deep/Directory.Build.props")))).ExemptsAsync(Project, WriteOfX, Token));

    [Fact]
    public async Task A_raw_entry_anchored_to_the_token_resolves_against_the_writing_fileAsync()
    {
        MsBuildCrossProjectWrite write = Write("$(MSBuildThisFileDirectory)b/b.csproj", path: "src/x.targets");

        Assert.True(await Rules().ExemptsAsync(Project, write, Token));
        Assert.False(await Rules().ExemptsAsync(Project, write with { Path = "other/x.targets" }, Token));
    }

    [Fact]
    public async Task Every_piece_of_an_expansion_must_declare_the_written_monikerAsync()
    {
        CrossProjectWriteRules rules = Rules([("Project", Defines(Prop("X", "../b/b.csproj;../c/c.csproj")))], singular: false);

        Assert.True(await rules.ExemptsAsync(Project, Write("$(X)", properties: "TargetFramework=net8.0", moniker: "net8.0"), Token));
        Assert.False(await rules.ExemptsAsync(Project, Write("$(X)", properties: "TargetFramework=net9.0", moniker: "net9.0"), Token));
    }
}
