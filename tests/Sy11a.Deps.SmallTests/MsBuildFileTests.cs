using Sy11a.Deps.Inputs;
using static Sy11a.Deps.SmallTests.TestText;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// What a project or props file states (0011 R-001): the <c>TargetFramework</c> and <c>TargetFrameworks</c> elements with their
/// lines, evaluation order and whether anything conditions them, every property definition of an evaluated <c>PropertyGroup</c>,
/// the definitions of the watched names (moniker overrides and import hooks) from every other place, the same two framework names
/// outside an evaluated group as strays, every <c>Import</c> with its line, every SDK name, and the contract's crossing task
/// (issue #993): ANY element inside a <c>Target</c> that carries a <c>Projects</c> attribute, with the raw text of the lists
/// the allowlist contract judges and the moniker they may name — none where the gate cannot read one literally, a list that
/// carries an expansion token or claims a parameter under two spellings (review r40) —
/// beside the property definitions from inside a <c>Target</c> subtree (review r40). The collection is
/// lenient on purpose: judging what was collected is the resolver's job.
/// </summary>
public sealed class MsBuildFileTests
{
    private const string ProjectPath = "src/a/a.csproj";

    private static MsBuildDocument Read(string text) => MsBuildFile.Read(ProjectPath, text);

    private static MsBuildTargetFramework Single(string text) => Assert.Single(Read(text).TargetFrameworks);

    [Fact]
    public void A_blank_path_is_an_argument_error() =>
        _ = Assert.Throws<ArgumentException>(() => MsBuildFile.Read(" ", "<Project/>"));

    [Fact]
    public void An_empty_project_states_nothing()
    {
        MsBuildDocument document = Read("<Project/>");

        Assert.Empty(document.TargetFrameworks);
        Assert.Empty(document.StrayTargetFrameworks);
        Assert.Empty(document.Properties);
        Assert.Empty(document.StrayProperties);
        Assert.Empty(document.Imports);
        Assert.Empty(document.Sdks);
    }

    [Fact]
    public void A_target_framework_has_its_name_value_path_and_line()
    {
        MsBuildTargetFramework element = Single(ProjectOf("net10.0"));

        Assert.Equal(new MsBuildTargetFramework("TargetFramework", "net10.0", ProjectPath, 3, Conditioned: false, Order: 1, UnderTargetOrUsingTask: false), element);
    }

    [Fact]
    public void The_plural_name_is_collected_as_its_own_element()
    {
        MsBuildTargetFramework element = Single(Project("<TargetFrameworks>net10.0;net9.0</TargetFrameworks>"));

        Assert.Equal("TargetFrameworks", element.Name);
        Assert.Equal("net10.0;net9.0", element.Value);
    }

    [Fact]
    public void The_value_is_the_raw_text_untrimmed() =>
        Assert.Equal(" net8.0 ", Single(ProjectOf(" net8.0 ")).Value);

    [Fact]
    public void An_empty_element_is_collected_with_an_empty_value() =>
        Assert.Equal(string.Empty, Single(Project("<TargetFramework/>")).Value);

    [Fact]
    public void A_CDATA_section_is_part_of_the_value() =>
        Assert.Equal("net8.0", Single(ProjectOf("<![CDATA[net8.0]]>")).Value);

    [Fact]
    public void A_comment_inside_the_value_is_dropped_and_the_text_around_it_is_joined() =>
        Assert.Equal("net8.0", Single(ProjectOf("net8<!-- x -->.0")).Value);

    [Fact]
    public void An_element_inside_the_value_rolls_its_text_into_the_parents()
    {
        MsBuildDocument document = Read(Project("<Fw>net<X>8</X>.0</Fw>"));

        Assert.Equal("net8.0", Assert.Single(document.Properties).Value);
    }

    [Fact]
    public void The_elements_are_in_document_order_each_at_its_own_line()
    {
        string text = Project("<TargetFramework>net9.0</TargetFramework>", "<TargetFrameworks>net8.0</TargetFrameworks>");

        MsBuildTargetFramework[] elements = [.. Read(text).TargetFrameworks];

        Assert.Equal([("TargetFramework", 3), ("TargetFrameworks", 4)], elements.Select(e => (e.Name, e.Line)));
    }

    // ---- conditions

    [Fact]
    public void An_element_with_its_own_Condition_is_conditioned()
    {
        string text = Project("<TargetFramework Condition=\"'$(X)' == 'y'\">net8.0</TargetFramework>");

        Assert.True(Single(text).Conditioned);
    }

    [Fact]
    public void An_element_in_a_PropertyGroup_with_a_Condition_is_conditioned()
    {
        string text = Lines("<Project>", "<PropertyGroup Condition=\"'$(X)' == 'y'\">", "<TargetFramework>net8.0</TargetFramework>", "</PropertyGroup>", "</Project>");

        Assert.True(Single(text).Conditioned);
    }

    [Fact]
    public void An_element_under_a_Choose_When_is_conditioned()
    {
        string text = Lines(
            "<Project><Choose><When Condition=\"true\">",
            "<PropertyGroup>",
            "<TargetFramework>net8.0</TargetFramework>",
            "</PropertyGroup>",
            "</When></Choose></Project>");

        Assert.True(Single(text).Conditioned);
    }

    [Fact]
    public void An_element_under_a_Choose_Otherwise_is_conditioned()
    {
        string text = Lines(
            "<Project><Choose><Otherwise>",
            "<PropertyGroup>",
            "<TargetFramework>net8.0</TargetFramework>",
            "</PropertyGroup>",
            "</Otherwise></Choose></Project>");

        Assert.True(Single(text).Conditioned);
    }

    [Fact]
    public void An_element_deep_under_a_Choose_is_conditioned_whatever_the_depth()
    {
        string text = Lines(
            "<Project><Choose><When Condition=\"a\"><Choose><Otherwise>",
            "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>",
            "</Otherwise></Choose></When></Choose></Project>");

        Assert.True(Single(text).Conditioned);
    }

    [Fact]
    public void An_unconditioned_group_next_to_a_conditioned_one_stays_unconditioned()
    {
        string text = Lines(
            "<Project>",
            "<PropertyGroup Condition=\"'$(X)' == 'y'\"><Other>1</Other></PropertyGroup>",
            "<PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>",
            "</Project>");

        Assert.False(Single(text).Conditioned);
    }

    // ---- properties

    [Fact]
    public void A_plain_property_is_a_definition_with_its_raw_value_place_and_order()
    {
        MsBuildDocument document = Read(Project("<Fw>net9.0</Fw>"));

        Assert.Equal(new MsBuildProperty("Fw", "net9.0", ProjectPath, 3, Conditioned: false, Order: 1), Assert.Single(document.Properties));
    }

    [Fact]
    public void Every_definition_is_kept_in_file_order_and_the_resolver_picks_the_last()
    {
        MsBuildDocument document = Read(Project("<Fw>net8.0</Fw>", "<Fw>net9.0</Fw>"));

        Assert.Equal([("Fw", "net8.0", 3), ("Fw", "net9.0", 4)], document.Properties.Select(p => (p.Name, p.Value, p.Line)));
    }

    [Fact]
    public void A_property_name_is_kept_as_written_for_the_resolver_to_match_ignoring_case()
    {
        MsBuildDocument document = Read(Project("<Fw>net8.0</Fw>", "<fw>net9.0</fw>"));

        Assert.Equal(["Fw", "fw"], document.Properties.Select(p => p.Name), StringComparer.Ordinal);
    }

    [Fact]
    public void A_property_with_its_own_Condition_is_collected_as_conditioned()
    {
        MsBuildProperty property = Assert.Single(Read(Project("<Fw Condition=\"true\">net8.0</Fw>")).Properties);

        Assert.True(property.Conditioned);
    }

    [Fact]
    public void A_property_in_a_conditioned_group_is_collected_as_conditioned()
    {
        string text = Lines("<Project>", "<PropertyGroup Condition=\"true\"><Fw>net8.0</Fw></PropertyGroup>", "</Project>");

        Assert.True(Assert.Single(Read(text).Properties).Conditioned);
    }

    [Fact]
    public void A_property_under_a_Choose_is_collected_as_conditioned()
    {
        string text = Lines("<Project><Choose><When Condition=\"true\"><PropertyGroup><Fw>net8.0</Fw></PropertyGroup></When></Choose></Project>");

        Assert.True(Assert.Single(Read(text).Properties).Conditioned);
    }

    [Fact]
    public void A_plain_property_next_to_a_conditioned_group_is_not_conditioned()
    {
        string text = Lines(
            "<Project>",
            "<PropertyGroup Condition=\"true\"><A>1</A></PropertyGroup>",
            "<PropertyGroup><B>2</B></PropertyGroup>",
            "</Project>");

        Assert.Equal([("A", true), ("B", false)], Read(text).Properties.Select(p => (p.Name, p.Conditioned)));
    }

    [Fact]
    public void An_element_outside_a_PropertyGroup_is_neither_a_definition_nor_a_stray_when_its_name_is_not_watched()
    {
        string text = Lines("<Project>", "<ItemGroup><Fw>net8.0</Fw></ItemGroup>", "</Project>");

        MsBuildDocument document = Read(text);

        Assert.Empty(document.Properties);
        Assert.Empty(document.StrayProperties);
    }

    [Fact]
    public void The_target_framework_elements_are_not_in_the_property_definitions()
    {
        MsBuildDocument document = Read(ProjectOf("net8.0"));

        Assert.DoesNotContain(document.Properties, p => string.Equals(p.Name, "TargetFramework", StringComparison.Ordinal));
        Assert.Empty(document.StrayProperties);
    }

    // ---- the places that are not evaluated

    [Fact]
    public void A_target_framework_element_under_a_Target_is_a_stray_and_not_a_declaration()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<PropertyGroup>",
            "<TargetFramework>net8.0</TargetFramework>",
            "</PropertyGroup>",
            "</Target>",
            "</Project>");

        MsBuildDocument document = Read(text);

        Assert.Empty(document.TargetFrameworks);
        Assert.Equal([("TargetFramework", "net8.0", 4)], document.StrayTargetFrameworks.Select(e => (e.Name, e.Value, e.Line)));
    }

    [Fact]
    public void A_target_framework_element_in_item_metadata_or_project_extensions_is_a_stray()
    {
        string metadata = Lines("<Project>", "<ItemGroup>", "<Compile Include=\"a.cs\">", "<TargetFrameworks>net8.0</TargetFrameworks>", "</Compile>", "</ItemGroup>", "</Project>");
        string extensions = Lines("<Project>", "<ProjectExtensions>", "<TargetFramework>net9.0</TargetFramework>", "</ProjectExtensions>", "</Project>");

        Assert.Equal([("TargetFrameworks", 4)], Read(metadata).StrayTargetFrameworks.Select(e => (e.Name, e.Line)));
        Assert.Equal([("TargetFramework", 3)], Read(extensions).StrayTargetFrameworks.Select(e => (e.Name, e.Line)));
        Assert.Empty(Read(metadata).TargetFrameworks);
        Assert.Empty(Read(extensions).TargetFrameworks);
    }

    [Fact]
    public void A_watched_property_under_a_Target_is_a_stray_with_its_raw_value_line_and_condition()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<PropertyGroup>",
            "<BaseIntermediateOutputPath Condition=\"true\"> x </BaseIntermediateOutputPath>",
            "<Harmless>1</Harmless>",
            "</PropertyGroup>",
            "</Target>",
            "</Project>");

        MsBuildDocument document = Read(text);

        Assert.Equal(
            new MsBuildProperty("BaseIntermediateOutputPath", " x ", ProjectPath, 4, Conditioned: true, Order: 1),
            Assert.Single(document.StrayProperties));
        Assert.Empty(document.Properties);
    }

    [Fact]
    public void A_watched_property_in_item_metadata_is_a_stray()
    {
        string text = Lines("<Project>", "<ItemGroup>", "<Compile Include=\"a.cs\">", "<TargetFrameworkMoniker>m</TargetFrameworkMoniker>", "</Compile>", "</ItemGroup>", "</Project>");

        MsBuildProperty stray = Assert.Single(Read(text).StrayProperties);

        Assert.Equal(("TargetFrameworkMoniker", "m", 4), (stray.Name, stray.Value, stray.Line));
    }

    [Fact]
    public void A_watched_property_in_ProjectExtensions_is_a_stray()
    {
        string text = Lines("<Project>", "<ProjectExtensions>", "<ImportDirectoryBuildProps>false</ImportDirectoryBuildProps>", "</ProjectExtensions>", "</Project>");

        MsBuildProperty stray = Assert.Single(Read(text).StrayProperties);

        Assert.Equal(("ImportDirectoryBuildProps", "false", 3), (stray.Name, stray.Value, stray.Line));
    }

    [Fact]
    public void A_watched_property_in_an_evaluated_group_is_a_definition_and_not_a_stray()
    {
        MsBuildDocument document = Read(Project("<TargetFrameworkVersion>v4.8</TargetFrameworkVersion>", "<DirectoryBuildPropsPath>x</DirectoryBuildPropsPath>"));

        Assert.Equal(["TargetFrameworkVersion", "DirectoryBuildPropsPath"], document.Properties.Select(p => p.Name), StringComparer.Ordinal);
        Assert.Empty(document.StrayProperties);
    }

    [Fact]
    public void A_watched_name_is_matched_ignoring_case_for_a_stray()
    {
        string text = Lines("<Project>", "<ProjectExtensions>", "<directorybuildpropspath>x</directorybuildpropspath>", "</ProjectExtensions>", "</Project>");

        Assert.Equal(["directorybuildpropspath"], Read(text).StrayProperties.Select(p => p.Name), StringComparer.Ordinal);
    }

    // ---- the place of a stray (issue #971)

    [Fact]
    public void A_stray_under_a_Target_says_it_is_under_one_and_a_stray_elsewhere_does_not()
    {
        string underTarget = Lines("<Project>", "<Target Name=\"T\">", "<PropertyGroup>", "<TargetFramework>net8.0</TargetFramework>", "</PropertyGroup>", "</Target>", "</Project>");
        string elsewhere = Lines("<Project>", "<ItemGroup>", "<Compile Include=\"a.cs\">", "<TargetFramework>net8.0</TargetFramework>", "</Compile>", "</ItemGroup>", "</Project>");

        Assert.True(Assert.Single(Read(underTarget).StrayTargetFrameworks).UnderTargetOrUsingTask);
        Assert.False(Assert.Single(Read(elsewhere).StrayTargetFrameworks).UnderTargetOrUsingTask);
    }

    [Fact]
    public void A_stray_under_a_UsingTask_says_it_is_under_one()
    {
        string text = Lines(
            "<Project>",
            "<UsingTask TaskName=\"T\">",
            "<PropertyGroup>",
            "<TargetFramework>net8.0</TargetFramework>",
            "</PropertyGroup>",
            "</UsingTask>",
            "</Project>");

        Assert.True(Assert.Single(Read(text).StrayTargetFrameworks).UnderTargetOrUsingTask);
    }

    [Fact]
    public void An_evaluated_declaration_says_it_is_under_no_target()
    {
        MsBuildTargetFramework element = Single(ProjectOf("net10.0"));

        Assert.False(element.UnderTargetOrUsingTask);
    }

    // ---- the mention the evaluated-files walk judges (issue #971)

    [Fact]
    public void An_evaluated_declaration_mentions_the_property()
        => Assert.True(Read(ProjectOf("net10.0")).MentionsTargetFramework);

    [Fact]
    public void A_stray_outside_a_Target_or_a_UsingTask_mentions_the_property()
    {
        string metadata = Lines("<Project>", "<ItemGroup>", "<Compile Include=\"a.cs\">", "<TargetFrameworks>net8.0</TargetFrameworks>", "</Compile>", "</ItemGroup>", "</Project>");
        string extensions = Lines("<Project>", "<ProjectExtensions>", "<TargetFramework>net9.0</TargetFramework>", "</ProjectExtensions>", "</Project>");

        Assert.True(Read(metadata).MentionsTargetFramework);
        Assert.True(Read(extensions).MentionsTargetFramework);
    }

    [Fact]
    public void A_stray_under_a_Target_or_a_UsingTask_is_no_mention()
    {
        string underTarget = Lines("<Project>", "<Target Name=\"T\">", "<PropertyGroup>", "<TargetFramework>net8.0</TargetFramework>", "</PropertyGroup>", "</Target>", "</Project>");
        string underTask = Lines("<Project>", "<UsingTask TaskName=\"T\">", "<PropertyGroup>", "<TargetFramework>net8.0</TargetFramework>", "</PropertyGroup>", "</UsingTask>", "</Project>");

        Assert.False(Read(underTarget).MentionsTargetFramework);
        Assert.False(Read(underTask).MentionsTargetFramework);
    }

    [Fact]
    public void A_file_that_says_nothing_of_the_property_is_no_mention()
    {
        string text = Lines("<Project>", "<Target Name=\"T\">", "<MSBuild Projects=\"p.csproj\" Properties=\"Configuration=$(Configuration);TargetFramework=netstandard2.0\" />", "</Target>", "</Project>");

        Assert.False(Read(text).MentionsTargetFramework);
    }

    // ---- the cross-project write the reader collects (issue #993)

    // The contract's crossing task (ruling 2026-10-30): ANY element
    // inside a `Target` that carries a `Projects` attribute, collected
    // with the raw lists the allowlist contract judges — the walks
    // clear or refuse it, the reader only carries what the text says.
    [Fact]
    public void An_MSBuild_task_under_a_Target_that_crosses_Projects_and_names_the_framework_is_collected()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Debug;TargetFramework=net8.0\" />",
            "</Target>",
            "</Project>");

        MsBuildDocument document = Read(text);

        Assert.Equal(
            new MsBuildCrossProjectWrite("MSBuild", "net8.0", "b.csproj", ProjectPath, 3, 1, Properties: "Configuration=Debug;TargetFramework=net8.0"),
            Assert.Single(document.CrossProjectWrites));
        Assert.False(document.MentionsTargetFramework);
    }

    [Fact]
    public void The_moniker_is_the_value_of_the_last_framework_pair_of_the_Properties_list()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"b.csproj\" Properties=\"TargetFramework=net8.0;Configuration=Debug;TargetFrameworks=net9.0\" />",
            "</Target>",
            "</Project>");

        Assert.Equal("net9.0", Assert.Single(Read(text).CrossProjectWrites).Moniker);
    }

    [Fact]
    public void The_framework_names_of_the_property_lists_are_matched_ignoring_case()
    {
        string properties = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"b.csproj\" PROPERTIES=\"targetframework=net8.0\" />",
            "</Target>",
            "</Project>");
        string removeProperties = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"b.csproj\" removeproperties=\"TARGETFRAMEWORKS\" />",
            "</Target>",
            "</Project>");

        Assert.Equal(["net8.0"], Read(properties).CrossProjectWrites.Select(w => w.Moniker), StringComparer.Ordinal);
        _ = Assert.Single(Read(removeProperties).CrossProjectWrites);
    }

    [Fact]
    public void A_RemoveProperties_write_and_a_pair_without_a_value_name_no_moniker()
    {
        string removeProperties = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"b.csproj\" RemoveProperties=\"Other;TargetFramework\" />",
            "</Target>",
            "</Project>");
        string noValue = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"b.csproj\" Properties=\"Configuration=Debug;TargetFramework\" />",
            "</Target>",
            "</Project>");

        Assert.All(Read(removeProperties).CrossProjectWrites, write => Assert.Null(write.Moniker));
        Assert.All(Read(noValue).CrossProjectWrites, write => Assert.Null(write.Moniker));
    }

    // The contract's collection (ruling 2026-10-30): ANY element inside
    // a `Target` that carries a `Projects` attribute is the write — the
    // task's name is not matched — and a call without one is nothing
    // the walks judge.
    [Fact]
    public void A_task_without_a_Projects_is_not_collected_and_any_task_name_with_one_is()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<CallTarget Targets=\"T2\" RemoveProperties=\"TargetFramework\" />",
            "<Foo Projects=\"b.csproj\" Properties=\"TargetFramework=net8.0\" />",
            "</Target>",
            "</Project>");

        MsBuildCrossProjectWrite write = Assert.Single(Read(text).CrossProjectWrites);

        Assert.Equal("Foo", write.Task);
        Assert.Equal("b.csproj", write.Projects);
    }

    // The moniker the equal-moniker arm reads comes from the one
    // setting list the contract reads — `Properties` — of any task name
    // the `Projects` attribute rides on.
    [Fact]
    public void Any_task_names_the_last_framework_pair_of_Properties_as_the_moniker()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<Foo Projects=\"b.csproj\" Properties=\"TargetFramework=net8.0\" />",
            "</Target>",
            "</Project>");

        Assert.Equal("net8.0", Assert.Single(Read(text).CrossProjectWrites).Moniker);
    }

    [Fact]
    public void A_task_call_under_a_UsingTask_subtree_is_inert()
    {
        string text = Lines(
            "<Project>",
            "<UsingTask TaskName=\"T\" TaskFactory=\"RoslynCodeTaskFactory\" AssemblyFile=\"$(MSBuildBinPath)/x.dll\">",
            "<Task>",
            "<MSBuild Projects=\"b.csproj\" Properties=\"TargetFramework=net8.0\" />",
            "</Task>",
            "</UsingTask>",
            "</Project>");

        Assert.Empty(Read(text).CrossProjectWrites);
    }

    [Fact]
    public void A_task_call_outside_any_Target_is_inert()
    {
        string text = Lines(
            "<Project>",
            "<MSBuild Projects=\"b.csproj\" Properties=\"TargetFramework=net8.0\" />",
            "</Project>");

        MsBuildDocument document = Read(text);

        Assert.Empty(document.CrossProjectWrites);
        Assert.False(document.MentionsTargetFramework);
    }

    // ---- the write the reader cannot read literally (review r40, M1 and M4)

    // MSBuild expands the property lists before the task parses them, so a
    // list the gate reads as text may name any value at all: the write is
    // collected, with no moniker the equality could ever clear.
    [Theory]
    [InlineData("Properties=\"$(P)\"")]
    [InlineData("Properties=\"@(P)\"")]
    [InlineData("Properties=\"%(P)\"")]
    [InlineData("RemoveProperties=\"$(P)\"")]
    [InlineData("RemoveProperties=\"TargetFramework=$(P)\"")]
    public void A_write_whose_list_carries_an_expansion_token_is_collected_with_no_moniker(string attributes)
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            $"<MSBuild Projects=\"b.csproj\" {attributes} />",
            "</Target>",
            "</Project>");

        MsBuildCrossProjectWrite write = Assert.Single(Read(text).CrossProjectWrites);

        Assert.Null(write.Moniker);
    }

    [Fact]
    public void A_write_that_names_the_framework_indirectly_is_collected_with_no_moniker()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"b.csproj\" Properties=\"TargetFramework=$(T)\" />",
            "</Target>",
            "</Project>");

        MsBuildCrossProjectWrite write = Assert.Single(Read(text).CrossProjectWrites);

        Assert.Null(write.Moniker);
    }

    // A parameter the element claims under two spellings is a claim whose
    // binding MSBuild does not establish, so the write is collected with no
    // moniker the equality could ever clear.
    [Fact]
    public void A_parameter_claimed_twice_is_collected_with_no_moniker()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"b.csproj\" PROJECTS=\"c.csproj\" Properties=\"TargetFramework=net8.0\" />",
            "</Target>",
            "</Project>");

        MsBuildCrossProjectWrite write = Assert.Single(Read(text).CrossProjectWrites);

        Assert.Null(write.Moniker);
        Assert.Equal("b.csproj", write.Projects);
    }

    // A namespace declaration is no task parameter: the build never sees it,
    // so the real attribute beside it is the one the gate reads.
    [Fact]
    public void A_namespace_declaration_is_no_task_parameter()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild xmlns:Projects=\"http://example.com/c.csproj\" Projects=\"b.csproj\" Properties=\"TargetFramework=net8.0\" />",
            "</Target>",
            "</Project>");

        MsBuildCrossProjectWrite write = Assert.Single(Read(text).CrossProjectWrites);

        Assert.Equal("b.csproj", write.Projects);
        Assert.Equal("net8.0", write.Moniker);
    }

    // The contract collects ANY element inside a `Target` that carries
    // a `Projects` attribute, its name kept as written — the refusal
    // names the task the way the file spells it.
    [Fact]
    public void Any_task_name_is_collected_with_the_name_as_written()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<foo Projects=\"b.csproj\" Properties=\"TargetFramework=net8.0\" />",
            "<MSBuild Projects=\"c.csproj\" Properties=\"TargetFramework=net9.0\" />",
            "</Target>",
            "</Project>");

        Assert.Equal(
            ["foo", "MSBuild"],
            Read(text).CrossProjectWrites.Select(write => write.Task),
            StringComparer.Ordinal);
    }

    // The reader collects the raw text of the property lists the
    // contract judges — `Properties`, `AdditionalProperties`,
    // `RemoveProperties`, `GlobalPropertiesToRemove` — beside the
    // `Projects`, whatever the lists say: the walks judge, the reader
    // only carries what the text says.
    [Fact]
    public void The_four_property_lists_are_collected_with_their_raw_text()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"b.csproj\" Properties=\"Configuration=Debug\" AdditionalProperties=\"Platform=AnyCPU\" RemoveProperties=\"SolutionDir\" GlobalPropertiesToRemove=\"SolutionPath\" />",
            "</Target>",
            "</Project>");

        MsBuildCrossProjectWrite write = Assert.Single(Read(text).CrossProjectWrites);

        Assert.Equal("b.csproj", write.Projects);
        Assert.Equal("Configuration=Debug", write.Properties);
        Assert.Equal("Platform=AnyCPU", write.AdditionalProperties);
        Assert.Equal("SolutionDir", write.RemoveProperties);
        Assert.Equal("SolutionPath", write.GlobalPropertiesToRemove);
    }

    // `UndefineProperties` is neither a task parameter the reader
    // collects nor a list the contract judges: the write is collected
    // beside it, the attribute's text carried in no field.
    [Fact]
    public void An_UndefineProperties_attribute_is_collected_as_no_list()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<MSBuild Projects=\"b.csproj\" UndefineProperties=\"TargetFramework\" />",
            "</Target>",
            "</Project>");

        MsBuildCrossProjectWrite write = Assert.Single(Read(text).CrossProjectWrites);

        Assert.Equal("b.csproj", write.Projects);
        Assert.Null(write.Properties);
        Assert.Null(write.AdditionalProperties);
        Assert.Null(write.RemoveProperties);
        Assert.Null(write.GlobalPropertiesToRemove);
        Assert.Null(write.Moniker);
    }

    // ---- the definitions under a `Target` (review r40, M2)

    // MSBuild evaluates an in-target group at execution time — the pass the
    // write's own task runs in — so the write's exemption refuses a `$(Name)`
    // so defined instead of judging it inert.
    [Fact]
    public void The_definitions_under_a_Target_are_collected()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<PropertyGroup>",
            "<OtherProject>b.csproj</OtherProject>",
            "</PropertyGroup>",
            "</Target>",
            "</Project>");

        MsBuildProperty property = Assert.Single(Read(text).TargetProperties);

        Assert.Equal("OtherProject", property.Name);
        Assert.Equal("b.csproj", property.Value);
    }

    // A task call is not a definition: only a `PropertyGroup` child sets a
    // property, and an element directly under a `Target` is a task call.
    [Fact]
    public void An_element_directly_under_a_Target_defines_no_property()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<OtherProject>b.csproj</OtherProject>",
            "</Target>",
            "</Project>");

        Assert.Empty(Read(text).TargetProperties);
    }

    // ---- the parameter of an inline task (issue #971)

    [Fact]
    public void An_inline_task_parameter_declares_no_property_and_no_framework()
    {
        string text = Lines(
            "<Project>",
            "<UsingTask TaskName=\"T\" TaskFactory=\"RoslynCodeTaskFactory\">",
            "<ParameterGroup>",
            "<BaseIntermediateOutputPath ParameterType=\"System.String\" Required=\"true\" />",
            "<TargetFramework ParameterType=\"System.String\" Required=\"true\" />",
            "</ParameterGroup>",
            "</UsingTask>",
            "</Project>");

        MsBuildDocument document = Read(text);

        Assert.Empty(document.Properties);
        Assert.Empty(document.StrayProperties);
        Assert.Empty(document.TargetFrameworks);
        Assert.Empty(document.StrayTargetFrameworks);
        Assert.False(document.MentionsTargetFramework);
    }

    [Fact]
    public void A_parameter_group_that_is_no_inline_task_parameter_fails_closed_into_the_strays()
    {
        string text = Lines(
            "<Project>",
            "<ParameterGroup>",
            "<BaseIntermediateOutputPath ParameterType=\"System.String\" Required=\"true\" />",
            "</ParameterGroup>",
            "</Project>");

        MsBuildDocument document = Read(text);

        Assert.Equal(["BaseIntermediateOutputPath"], document.StrayProperties.Select(p => p.Name), StringComparer.Ordinal);
        Assert.Empty(document.Properties);
    }

    [Fact]
    public void A_parameter_group_under_a_Target_fails_closed_into_the_strays()
    {
        string text = Lines(
            "<Project>",
            "<Target Name=\"T\">",
            "<ParameterGroup>",
            "<TargetFramework ParameterType=\"System.String\" Required=\"true\" />",
            "</ParameterGroup>",
            "</Target>",
            "</Project>");

        MsBuildDocument document = Read(text);

        _ = Assert.Single(document.StrayTargetFrameworks);
        Assert.False(document.MentionsTargetFramework);
    }

    [Theory]
    [InlineData("TargetFrameworkIdentifier", true)]
    [InlineData("TargetFrameworkVersion", true)]
    [InlineData("targetframeworkmoniker", true)]
    [InlineData("TargetFrameworkProfile", true)]
    [InlineData("TargetFramework", false)]
    [InlineData("TARGETFRAMEWORKS", false)]
    [InlineData("TargetFrameworksX", true)]
    [InlineData("MyTargetFramework", false)]
    [InlineData("Target", false)]
    public void A_name_that_starts_with_TargetFramework_overrides_the_moniker_unless_it_is_one_of_the_gates_two(string name, bool overrides) =>
        Assert.Equal(overrides, MsBuildFile.OverridesMoniker(name));

    [Theory]
    [InlineData("CustomBeforeMicrosoftCommonProps")]
    [InlineData("CustomAfterMicrosoftCommonProps")]
    [InlineData("CustomBeforeMicrosoftCommonTargets")]
    [InlineData("CustomAfterMicrosoftCommonTargets")]
    [InlineData("DirectoryBuildPropsPath")]
    [InlineData("DirectoryBuildTargetsPath")]
    [InlineData("DirectoryPackagesPropsPath")]
    [InlineData("MSBuildProjectExtensionsPath")]
    [InlineData("BaseIntermediateOutputPath")]
    [InlineData("ImportDirectoryBuildProps")]
    [InlineData("ImportDirectoryBuildTargets")]
    [InlineData("ImportDirectoryPackagesProps")]
    [InlineData("importdirectorybuildprops")]
    public void The_twelve_import_hooks_are_watched_in_any_case(string name)
    {
        Assert.True(MsBuildFile.IsImportHook(name));
        Assert.True(MsBuildFile.IsWatchedProperty(name));
    }

    [Theory]
    [InlineData("DirectoryBuildProps")]
    [InlineData("Harmless")]
    [InlineData("TargetFramework")]
    [InlineData("OutputPath")]
    public void Any_other_name_is_not_an_import_hook_and_the_gates_own_names_are_not_watched(string name)
    {
        Assert.False(MsBuildFile.IsImportHook(name));
        Assert.False(MsBuildFile.IsWatchedProperty(name));
    }

    // ---- imports

    [Fact]
    public void An_import_has_the_file_and_the_line_it_is_written_at()
    {
        string text = Lines("<Project>", "<PropertyGroup/>", "<Import Project=\"x.props\" />", "</Project>");

        MsBuildImport import = Assert.Single(Read(text).Imports);

        // The record's parts list compares by reference, so the fields are asserted one by one.
        Assert.Equal(ProjectPath, import.Path);
        Assert.Equal(3, import.Line);
        Assert.Equal(2, import.Order);
        Assert.Equal("x.props", import.Project);
        Assert.False(import.Conditioned);
        Assert.Null(import.Condition);
        Assert.Empty(import.ConditionParts);
        Assert.False(import.HasSdk);
    }

    [Fact]
    public void An_import_carries_the_raw_Project_value_and_its_Condition_flag()
    {
        string text = Lines(
            "<Project>",
            "<Import Project=\"$(MSBuildThisFileDirectory)../x.props\" />",
            "<Import Project=\"y.props\" Condition=\"'$(X)' == '1'\" />",
            "<Import Sdk=\"Microsoft.NET.Sdk\" />",
            "</Project>");

        MsBuildImport[] imports = [.. Read(text).Imports];

        Assert.Equal("$(MSBuildThisFileDirectory)../x.props", imports[0].Project);
        Assert.Equal("y.props", imports[1].Project);
        Assert.Null(imports[2].Project);
        Assert.Equal([false, true, false], imports.Select(i => i.Conditioned));
    }

    [Fact]
    public void An_import_with_an_Sdk_attribute_is_an_import_too()
    {
        string text = Lines("<Project>", "<Import Sdk=\"Microsoft.NET.Sdk\" Project=\"Sdk.targets\" />", "</Project>");

        Assert.Equal(2, Assert.Single(Read(text).Imports).Line);
    }

    [Fact]
    public void An_import_carries_the_raw_Condition_text_and_whether_it_carries_an_Sdk_at_all()
    {
        string text = Lines(
            "<Project>",
            "<Import Project=\"a.props\" />",
            "<Import Project=\"b.props\" Condition=\"'$(X)' == '1'\" />",
            "<Import Project=\"c.props\" Sdk=\"Microsoft.NET.Sdk\" />",
            "<Import Project=\"d.props\" Sdk=\"\" />",
            "</Project>");

        MsBuildImport[] imports = [.. Read(text).Imports];

        Assert.Null(imports[0].Condition);
        Assert.False(imports[0].HasSdk);
        Assert.Equal("'$(X)' == '1'", imports[1].Condition);
        Assert.True(imports[1].Conditioned);
        Assert.False(imports[1].HasSdk);
        Assert.Null(imports[2].Condition);
        Assert.True(imports[2].HasSdk);
        Assert.True(imports[3].HasSdk);
    }

    // ---- an import's condition is its place's fold (#1066, #1067)

    [Fact]
    public void An_import_under_a_When_is_an_invalid_place_not_an_import()
    {
        string text = Lines(
            "<Project><Choose><When Condition=\"'$(LoadShared)' == 'true'\">",
            "<Import Project=\"later.props\" />",
            "</When></Choose></Project>");

        MsBuildDocument document = Read(text);

        Assert.Empty(document.Imports);
        MsBuildInvalidPlaceImport invalid = Assert.Single(document.InvalidPlaceImports);
        Assert.Equal(ProjectPath, invalid.Path);
        Assert.Equal(2, invalid.Line);
        Assert.Equal("When", invalid.Place);
    }

    [Fact]
    public void An_import_under_an_Otherwise_is_an_invalid_place_not_an_import()
    {
        string text = Lines(
            "<Project><Choose><When Condition=\"'$(X)' == 'y'\"><PropertyGroup/></When><Otherwise>",
            "<Import Project=\"later.props\" />",
            "</Otherwise></Choose></Project>");

        MsBuildDocument document = Read(text);

        Assert.Empty(document.Imports);
        MsBuildInvalidPlaceImport invalid = Assert.Single(document.InvalidPlaceImports);
        Assert.Equal(2, invalid.Line);
        Assert.Equal("Otherwise", invalid.Place);
    }

    [Fact]
    public void An_import_in_a_nested_Choose_is_an_invalid_place_named_for_the_nearest_branch()
    {
        string text = Lines(
            "<Project><Choose><When Condition=\"'$(A)' == '1'\"><Choose><When Condition=\"'$(B)' == '2'\">",
            "<Import Project=\"later.props\" />",
            "</When></Choose></When></Choose></Project>");

        MsBuildDocument document = Read(text);

        Assert.Empty(document.Imports);
        MsBuildInvalidPlaceImport invalid = Assert.Single(document.InvalidPlaceImports);
        Assert.Equal(2, invalid.Line);
        Assert.Equal("When", invalid.Place);
    }

    [Fact]
    public void An_import_directly_under_a_Choose_is_an_invalid_place_too()
    {
        string text = Lines("<Project><Choose><Import Project=\"later.props\" /></Choose></Project>");

        MsBuildDocument document = Read(text);

        Assert.Empty(document.Imports);
        Assert.Equal("Choose", Assert.Single(document.InvalidPlaceImports).Place);
    }

    [Fact]
    public void The_invalid_place_refusal_names_the_file_the_line_and_the_element()
    {
        string text = Lines(
            "<Project><Choose><When Condition=\"true\">",
            "<Import Project=\"later.props\" />",
            "</When></Choose></Project>");

        MsBuildInvalidPlaceImport invalid = Assert.Single(Read(text).InvalidPlaceImports);

        Assert.Equal(
            $"the Import at {ProjectPath}:2 sits inside a When, an element that takes no Import (MSB4067), so the gate refuses it",
            invalid.Refusal());
    }

    [Fact]
    public void An_import_in_a_conditioned_ImportGroup_alone_carries_the_groups_text()
    {
        string text = Lines(
            "<Project><ImportGroup Condition=\"'$(G)' == 'g'\">",
            "<Import Project=\"later.props\" />",
            "</ImportGroup></Project>");

        MsBuildImport import = Assert.Single(Read(text).Imports);

        Assert.True(import.Conditioned);
        Assert.Equal("'$(G)' == 'g'", import.Condition);
        Assert.Equal(["'$(G)' == 'g'"], import.ConditionParts);
    }

    [Fact]
    public void An_import_in_a_conditioned_ImportGroup_with_its_own_Condition_carries_the_conjunction()
    {
        string text = Lines(
            "<Project><ImportGroup Condition=\"'$(G)' == 'g'\">",
            "<Import Project=\"later.props\" Condition=\"Exists('later.props')\" />",
            "</ImportGroup></Project>");

        MsBuildImport import = Assert.Single(Read(text).Imports);

        Assert.True(import.Conditioned);
        Assert.Equal("('$(G)' == 'g') and (Exists('later.props'))", import.Condition);
        Assert.Equal(["'$(G)' == 'g'", "Exists('later.props')"], import.ConditionParts);
    }

    [Fact]
    public void An_unclosed_reference_in_a_group_part_stays_unclosed_in_its_part()
    {
        string text = Lines(
            "<Project><ImportGroup Condition=\"'$(Foo' == 'x'\">",
            "<Import Project=\"later.props\" Condition=\"Exists('later.props')\" />",
            "</ImportGroup></Project>");

        MsBuildImport import = Assert.Single(Read(text).Imports);

        Assert.Equal(["'$(Foo' == 'x'", "Exists('later.props')"], import.ConditionParts);
    }

    [Fact]
    public void An_import_in_an_ImportGroup_without_a_Condition_is_unconditioned()
    {
        string text = Lines("<Project><ImportGroup><Import Project=\"later.props\" /></ImportGroup></Project>");

        MsBuildImport import = Assert.Single(Read(text).Imports);

        Assert.False(import.Conditioned);
        Assert.Null(import.Condition);
    }

    [Fact]
    public void An_import_under_a_When_without_a_Condition_is_an_invalid_place_too()
    {
        string text = Lines("<Project><Choose><When><Import Project=\"later.props\" /></When></Choose></Project>");

        MsBuildDocument document = Read(text);

        Assert.Empty(document.Imports);
        Assert.Equal("When", Assert.Single(document.InvalidPlaceImports).Place);
    }

    [Fact]
    public void A_Condition_on_a_Choose_or_an_Otherwise_changes_nothing_about_the_refusal()
    {
        string text = Lines(
            "<Project><Choose Condition=\"'$(C)' == 'c'\"><When Condition=\"a\"><PropertyGroup/></When><Otherwise Condition=\"'$(O)' == 'o'\">",
            "<Import Project=\"later.props\" />",
            "</Otherwise></Choose></Project>");

        MsBuildDocument document = Read(text);

        Assert.Empty(document.Imports);
        Assert.Equal("Otherwise", Assert.Single(document.InvalidPlaceImports).Place);
    }

    [Fact]
    public void An_import_in_a_ImportGroup_inside_a_Choose_is_still_an_invalid_place()
    {
        string text = Lines(
            "<Project><Choose><When Condition=\"a\"><ImportGroup>",
            "<Import Project=\"later.props\" />",
            "</ImportGroup></When></Choose></Project>");

        MsBuildDocument document = Read(text);

        Assert.Empty(document.Imports);
        Assert.Equal("When", Assert.Single(document.InvalidPlaceImports).Place);
    }

    [Fact]
    public void An_import_in_a_group_or_with_content_is_found_in_close_order()
    {
        string text = Lines(
            "<Project>",
            "<ImportGroup><Import Project=\"a\"/></ImportGroup>",
            "<Import Project=\"b\"></Import>",
            "</Project>");

        Assert.Equal([2, 3], Read(text).Imports.Select(i => i.Line));
    }

    [Fact]
    public void An_import_after_an_element_has_a_later_order_and_one_before_it_an_earlier_one()
    {
        string text = Lines(
            "<Project>",
            "<Import Project=\"before.props\" />",
            "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>",
            "<Import Project=\"after.targets\" />",
            "</Project>");

        MsBuildDocument document = Read(text);

        MsBuildTargetFramework element = Assert.Single(document.TargetFrameworks);
        Assert.Equal([true, false], document.Imports.Select(i => i.Order < element.Order));
    }

    // ---- SDK names

    [Fact]
    public void The_root_Sdk_attribute_names_each_sdk_with_the_version_suffix_stripped()
    {
        string text = Lines("<Project Sdk=\"Microsoft.NET.Sdk;Other.Sdk/1.2.3\">", "</Project>");

        Assert.Equal([("Microsoft.NET.Sdk", 1), ("Other.Sdk", 1)], Read(text).Sdks.Select(s => (s.Name, s.Line)));
    }

    [Fact]
    public void An_Sdk_element_and_an_Import_with_an_Sdk_attribute_name_an_sdk_wherever_they_sit()
    {
        string text = Lines(
            "<Project>",
            "<Sdk Name=\"Sdk.One/2.0\" />",
            "<ImportGroup><Import Sdk=\"Sdk.Two\" Project=\"Sdk.props\" /></ImportGroup>",
            "</Project>");

        MsBuildDocument document = Read(text);

        Assert.Equal([("Sdk.One", 2), ("Sdk.Two", 3)], document.Sdks.Select(s => (s.Name, s.Line)));
        Assert.All(document.Sdks, s => Assert.Equal(ProjectPath, s.Path));
    }

    [Theory]
    [InlineData("<Project>", "</Project>")]
    [InlineData("<Project Sdk=\"\">", "</Project>")]
    [InlineData("<Project Sdk=\"/1.0\">", "</Project>")]
    [InlineData("<Project Sdk=\";\">", "</Project>")]
    [InlineData("<Project><Sdk />", "</Project>")]
    [InlineData("<Project><Import Project=\"x\" />", "</Project>")]
    [InlineData("<Project><Other Sdk=\"Not.Read\" />", "</Project>")]
    public void No_name_or_an_empty_one_declares_no_sdk(string open, string close) =>
        Assert.Empty(Read(open + close).Sdks);

    [Fact]
    public void A_padded_sdk_name_is_kept_as_written()
    {
        string text = Lines("<Project Sdk=\" Microsoft.NET.Sdk\">", "</Project>");

        Assert.Equal([" Microsoft.NET.Sdk"], Read(text).Sdks.Select(s => s.Name), StringComparer.Ordinal);
    }

    [Fact]
    public void Malformed_XML_is_the_safe_readers_refusal_naming_this_file()
    {
        TfmUnreadableException ex = Assert.Throws<TfmUnreadableException>(() => Read("<Project><A></Project>"));

        Assert.StartsWith("src/a/a.csproj: not well-formed XML: ", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_DTD_is_the_safe_readers_refusal_naming_this_file()
    {
        TfmUnreadableException ex = Assert.Throws<TfmUnreadableException>(() => Read("<!DOCTYPE Project><Project/>"));

        Assert.Equal("src/a/a.csproj: a DTD is not read", ex.Message);
    }
}
