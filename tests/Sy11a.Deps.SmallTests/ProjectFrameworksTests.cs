using System.Globalization;
using Sy11a.Deps.Inputs;
using static Sy11a.Deps.SmallTests.TestText;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The target frameworks of one project from its text and the nearest props text (0011 R-001, plan ruling "Target frameworks
/// without a build"): what resolves, what is the one SYV-TFM refusal and with which exact message, and the bounds of the
/// property expansion (8 levels, 256 references, 4096 characters). Pure: no file, no git.
/// </summary>
public sealed class ProjectFrameworksTests
{
    private const string ProjectPath = "a.csproj";

    private const string PropsPath = "Directory.Build.props";

    private static ProjectFrameworksResult Resolve(string project, string? props = null)
        => ProjectFrameworks.Resolve(ProjectPath, MsBuildFile.Read(ProjectPath, project), props is null ? null : MsBuildFile.Read(PropsPath, props));

    private static (string Moniker, string Path, int Line)[] Declared(ProjectFrameworksResult result)
    {
        Assert.True(result.Problem is null, "refused: " + result.Problem);
        return [.. result.Frameworks.Select(f => (f.Moniker, f.Path, f.Line))];
    }

    private static string Refused(ProjectFrameworksResult result)
    {
        Assert.True(result.IsRefused, "declared: " + string.Join(',', result.Frameworks.Select(f => f.Moniker)));
        Assert.Empty(result.Frameworks);
        return result.Problem!;
    }

    private static string Cut(string value) => value[..79] + "…";

    private static string At(string file, int line) => string.Create(CultureInfo.InvariantCulture, $"{file}:{line}");

    // ---- what resolves

    [Fact]
    public void A_literal_framework_is_declared_at_the_line_it_is_written() =>
        Assert.Equal([("net10.0", ProjectPath, 3)], Declared(Resolve(ProjectOf("net10.0"))));

    [Fact]
    public void A_list_is_split_on_semicolons_trimmed_and_the_empty_parts_are_dropped()
    {
        string project = Project("<TargetFrameworks> net10.0 ; ;net9.0-windows </TargetFrameworks>");

        Assert.Equal([("net10.0", ProjectPath, 3), ("net9.0-windows", ProjectPath, 3)], Declared(Resolve(project)));
    }

    [Fact]
    public void The_props_declaration_stands_when_the_project_declares_none()
    {
        Assert.Equal(
            [("net9.0", PropsPath, 3)],
            Declared(Resolve(Project("<Other>1</Other>"), ProjectOf("net9.0"))));
    }

    [Fact]
    public void The_projects_own_declaration_is_the_last_word_over_the_props()
    {
        Assert.Equal(
            [("net10.0", ProjectPath, 3)],
            Declared(Resolve(ProjectOf("net10.0"), ProjectOf("net8.0"))));
    }

    [Fact]
    public void Within_one_file_the_last_element_wins()
    {
        string project = Project("<TargetFramework>net8.0</TargetFramework>", "<TargetFramework>net10.0</TargetFramework>");

        Assert.Equal([("net10.0", ProjectPath, 4)], Declared(Resolve(project)));
    }

    [Fact]
    public void A_props_side_of_null_is_no_props()
    {
        string noDeclaration = Project("<Other>1</Other>");

        Assert.Equal(
            "a.csproj: no target framework is declared",
            Refused(ProjectFrameworks.Resolve(ProjectPath, MsBuildFile.Read(ProjectPath, noDeclaration), props: null)));
        Assert.Equal(
            "a.csproj: no target framework is declared",
            Refused(ProjectFrameworks.Resolve(ProjectPath, MsBuildFile.Read(ProjectPath, noDeclaration), props: MsBuildFile.Read(PropsPath, "<Project />"))));
    }

    [Fact]
    public void A_blank_project_path_is_an_argument_error() =>
        _ = Assert.Throws<ArgumentException>(() => ProjectFrameworks.Resolve(" ", MsBuildFile.Read(ProjectPath, ProjectOf("net8.0")), props: null));

    // ---- references

    [Fact]
    public void A_reference_to_a_property_of_the_same_file_resolves_and_points_at_its_definition()
    {
        string project = Project("<Fw>net9.0</Fw>", "<TargetFramework>$(Fw)</TargetFramework>");

        Assert.Equal([("net9.0", ProjectPath, 3)], Declared(Resolve(project)));
    }

    [Fact]
    public void A_reference_to_a_property_of_the_props_resolves_and_points_at_the_definition_that_wrote_the_text()
    {
        Assert.Equal(
            [("net9.0", PropsPath, 3)],
            Declared(Resolve(ProjectOf("$(Fw)"), Project("<Fw>net9.0</Fw>"))));
    }

    [Fact]
    public void The_projects_definition_overrides_the_props_definition()
    {
        string project = Project("<Fw>net9.0</Fw>", "<TargetFramework>$(Fw)</TargetFramework>");

        Assert.Equal([("net9.0", ProjectPath, 3)], Declared(Resolve(project, Project("<Fw>net8.0</Fw>"))));
    }

    [Fact]
    public void References_resolve_through_each_other_and_mix_with_literal_text()
    {
        string project = Project("<Major>9</Major>", "<Fw>net$(Major).0</Fw>", "<TargetFrameworks>$(Fw);net10.0</TargetFrameworks>");

        // net9.0 is written by Fw (line 4) and Major (line 3), the first run being Fw's; net10.0 is the element's own literal.
        Assert.Equal([("net9.0", ProjectPath, 4), ("net10.0", ProjectPath, 5)], Declared(Resolve(project)));
    }

    [Fact]
    public void A_reference_the_files_do_not_define_is_refused_naming_it()
    {
        string message = Refused(Resolve(ProjectOf("$(Missing)")));

        Assert.Equal(
            "a.csproj: the value '$(Missing)' at a.csproj:3 references $(Missing), which neither file defines",
            message);
    }

    [Fact]
    public void A_reference_to_a_definition_in_a_conditioned_group_is_refused_naming_the_definition()
    {
        string project = Lines(
            "<Project>",
            "<PropertyGroup Condition=\"true\"><Fw>net9.0</Fw></PropertyGroup>",
            "<PropertyGroup><TargetFramework>$(Fw)</TargetFramework></PropertyGroup>",
            "</Project>");

        Assert.Equal(
            "a.csproj: the value '$(Fw)' at a.csproj:3 references $(Fw), whose definition at a.csproj:2 carries a Condition",
            Refused(Resolve(project)));
    }

    [Fact]
    public void Two_properties_that_refer_to_each_other_through_redefinitions_are_a_cycle()
    {
        string project = Project("<A>net8.0</A>", "<B>$(A)</B>", "<A>$(B)</A>", "<TargetFramework>$(A)</TargetFramework>");

        Assert.Equal(
            "a.csproj: the value '$(A)' at a.csproj:6 resolves through a cycle of properties",
            Refused(Resolve(project)));
    }

    [Fact]
    public void A_reference_to_a_property_defined_further_down_is_not_defined_before_the_reference()
    {
        string project = Project("<A>$(B)</A>", "<B>net8.0</B>", "<TargetFramework>$(A)</TargetFramework>");

        Assert.Equal(
            "a.csproj: the value '$(A)' at a.csproj:5 references $(B), which neither file defines before the reference",
            Refused(Resolve(project)));
    }

    [Fact]
    public void A_reference_defined_after_the_element_is_not_defined_before_the_reference()
    {
        string project = Project("<TargetFramework>$(Fw)</TargetFramework>", "<Fw>net8.0</Fw>");

        Assert.Equal(
            "a.csproj: the value '$(Fw)' at a.csproj:3 references $(Fw), which neither file defines before the reference",
            Refused(Resolve(project)));
    }

    [Fact]
    public void An_import_between_the_definition_and_the_element_is_refused_naming_both_places()
    {
        string project = Lines(
            "<Project>",
            "<PropertyGroup><Fw>net9.0</Fw></PropertyGroup>",
            "<Import Project=\"x.props\" />",
            "<PropertyGroup><TargetFramework>$(Fw)</TargetFramework></PropertyGroup>",
            "</Project>");

        Assert.Equal(
            "a.csproj: the value '$(Fw)' at a.csproj:4 references $(Fw) defined at a.csproj:2, and the Import at a.csproj:3 is evaluated between that definition and the element",
            Refused(Resolve(project)));
    }

    [Fact]
    public void An_import_of_the_project_lies_between_a_props_definition_and_the_projects_element()
    {
        string project = Lines(
            "<Project>",
            "<Import Project=\"x.props\" />",
            "<PropertyGroup><TargetFramework>$(Fw)</TargetFramework></PropertyGroup>",
            "</Project>");

        Assert.Equal(
            "a.csproj: the value '$(Fw)' at a.csproj:3 references $(Fw) defined at Directory.Build.props:3, and the Import at a.csproj:2 is evaluated between that definition and the element",
            Refused(Resolve(project, Project("<Fw>net9.0</Fw>"))));
    }

    [Fact]
    public void An_import_before_the_definition_cannot_change_it_and_is_not_a_problem()
    {
        string project = Lines(
            "<Project>",
            "<Import Project=\"x.props\" />",
            "<PropertyGroup><Fw>net9.0</Fw><TargetFramework>$(Fw)</TargetFramework></PropertyGroup>",
            "</Project>");

        Assert.Equal([("net9.0", ProjectPath, 3)], Declared(Resolve(project)));
    }

    [Fact]
    public void A_property_that_refers_to_itself_is_a_cycle()
    {
        string project = Project("<Fw>$(Fw)</Fw>", "<TargetFramework>$(Fw)</TargetFramework>");

        Assert.Equal(
            "a.csproj: the value '$(Fw)' at a.csproj:4 resolves through a cycle of properties",
            Refused(Resolve(project)));
    }

    [Theory]
    [InlineData("$(Foo:Bar)", "$(Foo:Bar)")]
    [InlineData("$([System.IO.Path]::GetFullPath('x'))", "$([System.IO.Path]::GetFullPath('x')")]
    [InlineData("@(Compile)", "@(")]
    [InlineData("%(Identity)", "%(")]
    [InlineData("net8.0$(Unclosed", "$(")]
    public void What_the_gate_does_not_evaluate_is_refused_naming_the_token(string value, string token)
    {
        string message = Refused(Resolve(ProjectOf(value)));

        Assert.Equal(
            $"a.csproj: the value '{value}' at a.csproj:3 uses '{token}', which the gate does not evaluate",
            message);
    }

    // ---- the bounds of the expansion

    private static string Chain(int links)
    {
        // P0 is the literal; P(i) = $(P(i-1)); the framework refers to the last.
        List<string> elements = ["<P0>net8.0</P0>"];
        for (int i = 1; i <= links; i++)
        {
            elements.Add(string.Create(CultureInfo.InvariantCulture, $"<P{i}>$(P{i - 1})</P{i}>"));
        }

        elements.Add(string.Create(CultureInfo.InvariantCulture, $"<TargetFramework>$(P{links})</TargetFramework>"));
        return Project([.. elements]);
    }

    [Fact]
    public void A_chain_of_seven_links_resolves() =>
        Assert.Equal("net8.0", Assert.Single(Declared(Resolve(Chain(7)))).Moniker);

    [Fact]
    public void A_chain_of_eight_links_is_more_than_8_levels_and_refused()
    {
        string message = Refused(Resolve(Chain(8)));

        Assert.Equal(
            "a.csproj: the value '$(P8)' at a.csproj:12 resolves through more than 8 levels of properties",
            message);
    }

    [Fact]
    public void Exactly_256_references_are_within_the_budget()
    {
        string value = string.Concat(Enumerable.Repeat("$(A)", 256));
        string project = Project("<A>net8.0</A>", $"<TargetFramework>{value}</TargetFramework>");

        (string moniker, _, _) = Assert.Single(Declared(Resolve(project)));

        Assert.Equal(string.Concat(Enumerable.Repeat("net8.0", 256)), moniker);
    }

    [Fact]
    public void One_more_reference_than_256_is_past_the_budget_and_the_quoted_value_is_cut()
    {
        string value = string.Concat(Enumerable.Repeat("$(A)", 257));
        string project = Project("<A>net8.0</A>", $"<TargetFramework>{value}</TargetFramework>");

        string message = Refused(Resolve(project));

        Assert.Equal($"a.csproj: the value '{Cut(value)}' at a.csproj:4 expands past 256 references", message);
    }

    [Fact]
    public void A_value_that_multiplies_at_every_level_is_stopped_by_the_reference_budget()
    {
        List<string> elements = ["<P0>x</P0>"];
        for (int i = 1; i <= 4; i++)
        {
            string reference = string.Create(CultureInfo.InvariantCulture, $"$(P{i - 1})");
            elements.Add(string.Create(CultureInfo.InvariantCulture, $"<P{i}>{string.Concat(Enumerable.Repeat(reference, 4))}</P{i}>"));
        }

        elements.Add("<TargetFramework>$(P4)</TargetFramework>");

        string message = Refused(Resolve(Project([.. elements])));

        Assert.Equal("a.csproj: the value '$(P4)' at a.csproj:8 expands past 256 references", message);
    }

    [Fact]
    public void An_expansion_of_exactly_4096_characters_is_within_the_bound()
    {
        string project = Project($"<A>{new string('x', 1024)}</A>", "<TargetFramework>$(A)$(A)$(A)$(A)</TargetFramework>");

        (string moniker, _, _) = Assert.Single(Declared(Resolve(project)));

        Assert.Equal(4096, moniker.Length);
    }

    [Fact]
    public void An_expansion_past_4096_characters_is_refused()
    {
        string project = Project($"<A>{new string('x', 1024)}</A>", "<TargetFramework>$(A)$(A)$(A)$(A)$(A)</TargetFramework>");

        Assert.Equal(
            "a.csproj: the value '$(A)$(A)$(A)$(A)$(A)' at a.csproj:4 expands past 4096 characters",
            Refused(Resolve(project)));
    }

    [Fact]
    public void A_literal_value_past_4096_characters_is_refused_the_same_way()
    {
        string value = new('a', 4097);

        string message = Refused(Resolve(ProjectOf(value)));

        Assert.Equal($"a.csproj: the value '{Cut(value)}' at a.csproj:3 expands past 4096 characters", message);
    }

    [Fact]
    public void A_small_definition_repeated_into_a_large_one_is_stopped_by_the_length()
    {
        string project = Project(
            $"<P0>{new string('x', 2000)}</P0>",
            "<P1>$(P0)$(P0)$(P0)</P1>",
            "<TargetFramework>$(P1)</TargetFramework>");

        Assert.Equal(
            "a.csproj: the value '$(P1)' at a.csproj:5 expands past 4096 characters",
            Refused(Resolve(project)));
    }

    // ---- conditions

    [Fact]
    public void An_element_with_a_Condition_is_refused()
    {
        string project = Project("<TargetFramework Condition=\"'$(X)' == 'y'\">net8.0</TargetFramework>");

        Assert.Equal(
            "a.csproj: the TargetFramework 'net8.0' at a.csproj:3 carries a Condition",
            Refused(Resolve(project)));
    }

    [Fact]
    public void An_element_in_a_conditioned_group_is_refused()
    {
        string project = Lines(
            "<Project>",
            "<PropertyGroup Condition=\"'$(X)' == 'y'\">",
            "<TargetFrameworks>net8.0;net9.0</TargetFrameworks>",
            "</PropertyGroup>",
            "</Project>");

        Assert.Equal(
            "a.csproj: the TargetFrameworks 'net8.0;net9.0' at a.csproj:3 carries a Condition",
            Refused(Resolve(project)));
    }

    [Theory]
    [InlineData("<When Condition=\"true\">", "</When>")]
    [InlineData("<Otherwise>", "</Otherwise>")]
    public void An_element_chosen_by_a_Choose_is_refused(string open, string close)
    {
        string project = Lines(
            "<Project><Choose>" + open,
            "<PropertyGroup>",
            "<TargetFramework>net8.0</TargetFramework>",
            "</PropertyGroup>",
            close + "</Choose></Project>");

        Assert.Equal(
            "a.csproj: the TargetFramework 'net8.0' at a.csproj:3 carries a Condition",
            Refused(Resolve(project)));
    }

    [Fact]
    public void A_conditioned_element_in_the_props_is_refused_even_when_the_project_declares_its_own()
    {
        string props = Project("<TargetFramework Condition=\"true\">net8.0</TargetFramework>");

        Assert.Equal(
            "a.csproj: the TargetFramework 'net8.0' at Directory.Build.props:3 carries a Condition",
            Refused(Resolve(ProjectOf("net10.0"), props)));
    }

    [Fact]
    public void A_conditioned_element_is_refused_even_when_a_later_plain_one_would_win()
    {
        string project = Project(
            "<TargetFramework Condition=\"true\">net8.0</TargetFramework>",
            "<TargetFramework>net10.0</TargetFramework>");

        Assert.Equal(
            "a.csproj: the TargetFramework 'net8.0' at a.csproj:3 carries a Condition",
            Refused(Resolve(project)));
    }

    [Fact]
    public void A_long_value_in_a_refusal_is_cut_with_an_ellipsis_at_79_characters()
    {
        string value = new('a', 300);
        string project = Project($"<TargetFramework Condition=\"true\">{value}</TargetFramework>");

        Assert.Equal(
            $"a.csproj: the TargetFramework '{Cut(value)}' at a.csproj:3 carries a Condition",
            Refused(Resolve(project)));
    }

    [Fact]
    public void A_cut_never_splits_a_surrogate_pair()
    {
        string value = new string('a', 78) + "\U0001F600" + new string('b', 100);
        string project = Project($"<TargetFramework Condition=\"true\">{value}</TargetFramework>");

        Assert.Equal(
            $"a.csproj: the TargetFramework '{new string('a', 78)}…' at a.csproj:3 carries a Condition",
            Refused(Resolve(project)));
    }

    // ---- both names, missing, empty

    [Fact]
    public void Both_names_in_one_file_are_refused_with_both_values()
    {
        string project = Project("<TargetFramework>net8.0</TargetFramework>", "<TargetFrameworks>net9.0;net10.0</TargetFrameworks>");

        Assert.Equal(
            "a.csproj: both TargetFramework 'net8.0' at a.csproj:3 and TargetFrameworks 'net9.0;net10.0' at a.csproj:4",
            Refused(Resolve(project)));
    }

    [Fact]
    public void Both_names_across_the_two_files_are_refused_too()
    {
        string props = Project("<TargetFrameworks>net9.0;net10.0</TargetFrameworks>");

        Assert.Equal(
            "a.csproj: both TargetFramework 'net8.0' at a.csproj:3 and TargetFrameworks 'net9.0;net10.0' at Directory.Build.props:3",
            Refused(Resolve(ProjectOf("net8.0"), props)));
    }

    [Fact]
    public void No_declaration_at_all_is_refused()
    {
        Assert.Equal(
            "a.csproj: no target framework is declared",
            Refused(Resolve(Project("<Other>1</Other>"))));
    }

    [Fact]
    public void No_declaration_and_an_import_in_the_project_names_the_import()
    {
        string project = Lines("<Project>", "<Import Project=\"x.props\" />", "</Project>");

        Assert.Equal(
            "a.csproj: no target framework is declared; the Import at a.csproj:2 may bring one",
            Refused(Resolve(project)));
    }

    [Fact]
    public void No_declaration_and_imports_in_both_files_names_the_props_import_first()
    {
        string props = Lines("<Project>", "<PropertyGroup/>", "<Import Project=\"y.props\" />", "</Project>");
        string project = Lines("<Project>", "<Import Project=\"x.props\" />", "</Project>");

        Assert.Equal(
            "a.csproj: no target framework is declared; the Import at Directory.Build.props:3 may bring one",
            Refused(Resolve(project, props)));
    }

    [Theory]
    [InlineData("TargetFramework", "")]
    [InlineData("TargetFrameworks", ";;")]
    [InlineData("TargetFrameworks", " ; ")]
    public void A_value_that_states_no_framework_is_refused(string name, string value)
    {
        string project = Project($"<{name}>{value}</{name}>");

        Assert.Equal(
            $"a.csproj: the {name} '{value}' at a.csproj:3 states no framework",
            Refused(Resolve(project)));
    }

    // ---- imports

    [Fact]
    public void An_import_before_a_literal_value_cannot_override_it_and_is_not_read()
    {
        string project = Lines(
            "<Project>",
            "<Import Project=\"x.props\" />",
            "<PropertyGroup>",
            "<TargetFramework>net8.0</TargetFramework>",
            "</PropertyGroup>",
            "</Project>");

        Assert.Equal([("net8.0", ProjectPath, 4)], Declared(Resolve(project)));
    }

    [Fact]
    public void An_import_after_the_projects_value_is_refused()
    {
        string project = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<TargetFramework>net8.0</TargetFramework>",
            "</PropertyGroup>",
            "<Import Project=\"x.targets\" />",
            "</Project>");

        Assert.Equal(
            "a.csproj: the Import at a.csproj:5 comes after the target framework 'net8.0' at a.csproj:3",
            Refused(Resolve(project)));
    }

    [Fact]
    public void An_import_after_the_props_value_is_refused_naming_the_props()
    {
        string props = Lines(
            "<Project>",
            "<PropertyGroup>",
            "<TargetFramework>net8.0</TargetFramework>",
            "</PropertyGroup>",
            "<Import Project=\"x.props\" />",
            "</Project>");

        Assert.Equal(
            "a.csproj: the Import at Directory.Build.props:5 comes after the target framework 'net8.0' at Directory.Build.props:3",
            Refused(Resolve(Project("<Other>1</Other>"), props)));
    }

    [Fact]
    public void An_import_in_the_project_is_evaluated_after_the_props_value_whatever_its_line()
    {
        string project = Lines("<Project>", "<Import Project=\"x.props\" />", "</Project>");

        Assert.Equal(
            "a.csproj: the Import at a.csproj:2 is evaluated after the TargetFramework 'net8.0' that Directory.Build.props:3 declares and may change it",
            Refused(Resolve(project, ProjectOf("net8.0"))));
    }

    [Fact]
    public void An_import_in_the_project_before_its_own_value_is_not_a_problem_even_with_a_props()
    {
        string project = Lines(
            "<Project>",
            "<Import Project=\"x.props\" />",
            "<PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>",
            "</Project>");

        Assert.Equal([("net10.0", ProjectPath, 3)], Declared(Resolve(project, ProjectOf("net8.0"))));
    }

    [Fact]
    public void An_import_with_an_Sdk_attribute_after_the_value_is_refused_like_any_import()
    {
        string project = Lines(
            "<Project>",
            "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>",
            "<Import Sdk=\"Microsoft.NET.Sdk\" Project=\"Sdk.targets\" />",
            "</Project>");

        Assert.Equal(
            "a.csproj: the Import at a.csproj:3 comes after the target framework 'net8.0' at a.csproj:2",
            Refused(Resolve(project)));
    }

    // ---- the cross-project write of the resolver's own arm (issue #993)

    // A project declaring net8.0 whose own `Target` writes a moniker into
    // another project across a `Projects` attribute: the task call sits on
    // line 6, after the declaration the resolver reads. The write names the
    // moniker literally — a list carrying an expansion token is one the gate
    // cannot read (review r40, M1) — for the resolver's own arm asks the
    // exemption, not the moniker.
    private static string ProjectOfWrite(string moniker)
    {
        return Lines(
            "<Project Sdk=\"Microsoft.NET.Sdk\">",
            "<PropertyGroup>",
            "<TargetFramework>net8.0</TargetFramework>",
            "</PropertyGroup>",
            "<Target Name=\"T\">",
            $"<MSBuild Projects=\"b.csproj\" Targets=\"GetTargetPath\" Properties=\"Configuration=Debug;TargetFramework={moniker}\" />",
            "</Target>",
            "</Project>");
    }

    [Fact]
    public void A_cross_project_write_nothing_exempts_refuses_naming_the_task_file_and_line()
    {
        Assert.Equal(
            "a.csproj: the MSBuild task at a.csproj:6 may set another project's target frameworks",
            Refused(Resolve(ProjectOfWrite("net9.0"))));
    }

    [Fact]
    public void A_cross_project_write_the_exemptions_clear_keeps_the_declaration()
    {
        ProjectFrameworksResult result = ProjectFrameworks.Resolve(
            ProjectPath,
            MsBuildFile.Read(ProjectPath, ProjectOfWrite("net9.0")),
            props: null,
            exempts: _ => true);

        Assert.Equal([("net8.0", ProjectPath, 3)], Declared(result));
    }

    [Fact]
    public void A_write_in_the_props_is_named_before_a_write_in_the_project()
    {
        string props = Lines(
            "<Project>",
            "<Target Name=\"P\">",
            "<MSBuild Projects=\"b.csproj\" Properties=\"TargetFramework=net10.0\" />",
            "</Target>",
            "</Project>");

        Assert.Equal(
            "a.csproj: the MSBuild task at Directory.Build.props:3 may set another project's target frameworks",
            Refused(Resolve(ProjectOfWrite("net9.0"), props)));
    }

    // ---- unreadable XML is the safe reader's refusal

    [Fact]
    public void A_DTD_in_the_project_throws_the_unreadable_exception_naming_the_project()
    {
        TfmUnreadableException ex = Assert.Throws<TfmUnreadableException>(
            () => Resolve("<!DOCTYPE Project><Project/>"));

        Assert.Equal("a.csproj: a DTD is not read", ex.Message);
    }

    [Fact]
    public void A_DTD_in_the_props_throws_the_unreadable_exception_naming_the_props()
    {
        TfmUnreadableException ex = Assert.Throws<TfmUnreadableException>(
            () => Resolve(ProjectOf("net8.0"), "<!DOCTYPE Project><Project/>"));

        Assert.Equal("Directory.Build.props: a DTD is not read", ex.Message);
    }

    [Fact]
    public void Malformed_project_text_throws_the_unreadable_exception()
    {
        TfmUnreadableException ex = Assert.Throws<TfmUnreadableException>(() => Resolve("<Project>"));

        Assert.StartsWith("a.csproj: not well-formed XML: ", ex.Message, StringComparison.Ordinal);
    }

    // ---- parser differential (suspected production gap, see the report)

    [Fact]
    public void A_property_name_in_another_case_is_never_read_past_silently()
    {
        // MSBuild property names are case-insensitive: the last element decides the build, so declaring net10.0
        // and then net8.0 under another spelling must not read as a clean net10.0.
        string project = Project("<TargetFramework>net10.0</TargetFramework>", "<targetframework>net8.0</targetframework>");

        ProjectFrameworksResult result = Resolve(project);

        Assert.True(
            result.IsRefused || result.Frameworks.Select(f => f.Moniker).SequenceEqual(["net8.0"], StringComparer.Ordinal),
            "declared " + string.Join(',', result.Frameworks.Select(f => f.Moniker)));
    }

    // ---- the properties that override the moniker, wherever they are written (d09o, review 1.4 item 1)

    private static string WithElementAt(string shape, string element)
    {
        return shape switch
        {
            "target" => Lines("<Project>", "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>", "<Target Name=\"T\">", "<PropertyGroup>", element, "</PropertyGroup>", "</Target>", "</Project>"),
            "extensions" => Lines("<Project>", "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>", "<ProjectExtensions>", element, "</ProjectExtensions>", "</Project>"),
            _ => Lines("<Project>", "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>", "<ItemGroup>", "<Compile Include=\"a.cs\">", element, "</Compile>", "</ItemGroup>", "</Project>"),
        };
    }

    [Theory]
    [InlineData("target", "TargetFrameworkIdentifier", 5)]
    [InlineData("target", "TargetFrameworkVersion", 5)]
    [InlineData("target", "BaseIntermediateOutputPath", 5)]
    [InlineData("target", "MSBuildProjectExtensionsPath", 5)]
    [InlineData("target", "CustomAfterMicrosoftCommonTargets", 5)]
    [InlineData("extensions", "TargetFrameworkIdentifier", 4)]
    [InlineData("extensions", "ImportDirectoryBuildProps", 4)]
    [InlineData("metadata", "TargetFrameworkMoniker", 5)]
    [InlineData("metadata", "DirectoryBuildPropsPath", 5)]
    public void An_override_or_import_hook_property_is_refused_in_a_Target_in_ProjectExtensions_and_in_item_metadata(string shape, string name, int line)
    {
        string project = WithElementAt(shape, $"<{name}>x</{name}>");

        Assert.Equal(
            $"a.csproj: sets {name} 'x' at {At("a.csproj", line)} outside a project PropertyGroup",
            Refused(Resolve(project)));
    }

    [Fact]
    public void An_override_property_in_the_props_is_refused_naming_the_props_file()
    {
        string props = WithElementAt("target", "<TargetFrameworkIdentifier>x</TargetFrameworkIdentifier>");

        Assert.Equal(
            "a.csproj: sets TargetFrameworkIdentifier 'x' at Directory.Build.props:5 outside a project PropertyGroup",
            Refused(Resolve(ProjectOf("net10.0"), props)));
    }

    [Fact]
    public void A_stray_in_the_props_is_named_before_a_stray_in_the_project()
    {
        string props = WithElementAt("extensions", "<ImportDirectoryBuildProps>false</ImportDirectoryBuildProps>");
        string project = WithElementAt("target", "<TargetFrameworkIdentifier>x</TargetFrameworkIdentifier>");

        Assert.Equal(
            "a.csproj: sets ImportDirectoryBuildProps 'false' at Directory.Build.props:4 outside a project PropertyGroup",
            Refused(Resolve(project, props)));
    }

    [Fact]
    public void The_first_stray_of_a_file_is_the_one_named()
    {
        string project = Lines(
            "<Project>",
            "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>",
            "<ProjectExtensions>",
            "<DirectoryBuildTargetsPath>first</DirectoryBuildTargetsPath>",
            "<DirectoryPackagesPropsPath>second</DirectoryPackagesPropsPath>",
            "</ProjectExtensions>",
            "</Project>");

        Assert.Equal(
            "a.csproj: sets DirectoryBuildTargetsPath 'first' at a.csproj:4 outside a project PropertyGroup",
            Refused(Resolve(project)));
    }

    [Fact]
    public void A_property_with_a_Condition_in_a_Target_is_refused_too()
    {
        string project = WithElementAt("target", "<BaseIntermediateOutputPath Condition=\"true\">x</BaseIntermediateOutputPath>");

        Assert.Equal(
            "a.csproj: sets BaseIntermediateOutputPath 'x' at a.csproj:5 outside a project PropertyGroup",
            Refused(Resolve(project)));
    }

    [Fact]
    public void A_long_value_of_a_stray_property_is_cut_at_the_quoting_cap()
    {
        string value = new('a', 300);
        string project = WithElementAt("target", $"<BaseIntermediateOutputPath>{value}</BaseIntermediateOutputPath>");

        Assert.Equal(
            $"a.csproj: sets BaseIntermediateOutputPath '{Cut(value)}' at a.csproj:5 outside a project PropertyGroup",
            Refused(Resolve(project)));
    }

    [Theory]
    [InlineData("target", "TargetFramework", 5)]
    [InlineData("extensions", "TargetFrameworks", 4)]
    [InlineData("metadata", "TargetFramework", 5)]
    public void A_framework_element_outside_a_project_PropertyGroup_is_refused_as_a_stray(string shape, string name, int line)
    {
        string project = WithElementAt(shape, $"<{name}>net9.0</{name}>");

        Assert.Equal(
            $"a.csproj: the {name} 'net9.0' at {At("a.csproj", line)} is a {name} outside a project PropertyGroup",
            Refused(Resolve(project)));
    }

    [Fact]
    public void A_framework_stray_in_the_props_is_refused_naming_the_props()
    {
        string props = WithElementAt("target", "<TargetFramework>net9.0</TargetFramework>");

        Assert.Equal(
            "a.csproj: the TargetFramework 'net9.0' at Directory.Build.props:5 is a TargetFramework outside a project PropertyGroup",
            Refused(Resolve(ProjectOf("net10.0"), props)));
    }

    [Theory]
    [InlineData("target")]
    [InlineData("extensions")]
    [InlineData("metadata")]
    public void A_harmless_property_in_a_Target_in_ProjectExtensions_or_metadata_is_not_a_problem(string shape)
    {
        string project = WithElementAt(shape, "<Harmless>1</Harmless>");

        Assert.Equal([("net8.0", ProjectPath, 2)], Declared(Resolve(project)));
    }

    // ---- the overrides and hooks in an evaluated group

    [Theory]
    [InlineData("TargetFrameworkIdentifier", "x")]
    [InlineData("TargetFrameworkVersion", "v4.8")]
    [InlineData("targetframeworkmoniker", "m")]
    public void A_property_that_overrides_the_moniker_in_a_project_group_is_refused(string name, string value)
    {
        string project = Project("<TargetFramework>net8.0</TargetFramework>", $"<{name}>{value}</{name}>");

        Assert.Equal(
            $"a.csproj: sets {name} '{value}' at a.csproj:4, which overrides the moniker",
            Refused(Resolve(project)));
    }

    [Fact]
    public void A_property_that_overrides_the_moniker_in_the_props_is_refused_naming_the_props()
    {
        Assert.Equal(
            "a.csproj: sets TargetFrameworkIdentifier 'x' at Directory.Build.props:3, which overrides the moniker",
            Refused(Resolve(ProjectOf("net10.0"), Project("<TargetFrameworkIdentifier>x</TargetFrameworkIdentifier>"))));
    }

    [Fact]
    public void An_override_in_the_props_is_named_before_one_in_the_project()
    {
        string project = Project("<TargetFramework>net8.0</TargetFramework>", "<TargetFrameworkVersion>v4.8</TargetFrameworkVersion>");

        Assert.Equal(
            "a.csproj: sets TargetFrameworkIdentifier 'x' at Directory.Build.props:3, which overrides the moniker",
            Refused(Resolve(project, Project("<TargetFrameworkIdentifier>x</TargetFrameworkIdentifier>"))));
    }

    [Fact]
    public void An_override_under_a_Choose_branch_is_refused_too()
    {
        string project = Lines(
            "<Project>",
            "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>",
            "<Choose><When Condition=\"true\">",
            "<PropertyGroup><TargetFrameworkVersion>v4.8</TargetFrameworkVersion></PropertyGroup>",
            "</When></Choose>",
            "</Project>");

        Assert.Equal(
            "a.csproj: sets TargetFrameworkVersion 'v4.8' at a.csproj:4, which overrides the moniker",
            Refused(Resolve(project)));
    }

    [Theory]
    [InlineData("CustomBeforeMicrosoftCommonProps")]
    [InlineData("CustomAfterMicrosoftCommonTargets")]
    [InlineData("DirectoryBuildPropsPath")]
    [InlineData("DirectoryBuildTargetsPath")]
    [InlineData("DirectoryPackagesPropsPath")]
    [InlineData("MSBuildProjectExtensionsPath")]
    [InlineData("BaseIntermediateOutputPath")]
    [InlineData("ImportDirectoryBuildProps")]
    [InlineData("ImportDirectoryBuildTargets")]
    [InlineData("importdirectorypackagesprops")]
    public void An_import_hook_property_in_a_project_group_is_refused(string name)
    {
        string project = Project("<TargetFramework>net8.0</TargetFramework>", $"<{name}>other</{name}>");

        Assert.Equal(
            $"a.csproj: sets {name} 'other' at a.csproj:4, which changes the build files MSBuild imports",
            Refused(Resolve(project)));
    }

    [Fact]
    public void An_import_hook_in_the_props_is_refused_naming_the_props()
    {
        Assert.Equal(
            "a.csproj: sets ImportDirectoryBuildTargets 'false' at Directory.Build.props:3, which changes the build files MSBuild imports",
            Refused(Resolve(ProjectOf("net10.0"), Project("<ImportDirectoryBuildTargets>false</ImportDirectoryBuildTargets>"))));
    }

    [Fact]
    public void An_override_is_named_before_an_import_hook()
    {
        string project = Project(
            "<TargetFramework>net8.0</TargetFramework>",
            "<DirectoryBuildPropsPath>x</DirectoryBuildPropsPath>",
            "<TargetFrameworkVersion>v4.8</TargetFrameworkVersion>");

        Assert.Equal(
            "a.csproj: sets TargetFrameworkVersion 'v4.8' at a.csproj:5, which overrides the moniker",
            Refused(Resolve(project)));
    }

    [Fact]
    public void A_stray_is_named_before_an_override_in_an_evaluated_group()
    {
        string project = Lines(
            "<Project>",
            "<PropertyGroup><TargetFramework>net8.0</TargetFramework><TargetFrameworkVersion>v4.8</TargetFrameworkVersion></PropertyGroup>",
            "<ProjectExtensions><ImportDirectoryBuildProps>false</ImportDirectoryBuildProps></ProjectExtensions>",
            "</Project>");

        Assert.Equal(
            "a.csproj: sets ImportDirectoryBuildProps 'false' at a.csproj:3 outside a project PropertyGroup",
            Refused(Resolve(project)));
    }

    // ---- the SDK allowlist

    [Theory]
    [InlineData("Microsoft.NET.Sdk")]
    [InlineData("Microsoft.NET.Sdk.Web")]
    [InlineData("Microsoft.NET.Sdk.Worker")]
    [InlineData("Microsoft.NET.Sdk.Razor")]
    [InlineData("Microsoft.NET.Sdk.BlazorWebAssembly")]
    [InlineData("Microsoft.NET.Sdk.WindowsDesktop")]
    [InlineData("Aspire.AppHost.Sdk")]
    [InlineData("MSTest.Sdk")]
    [InlineData("microsoft.net.sdk.web")]
    [InlineData("Microsoft.NET.Sdk/10.0.100")]
    [InlineData("Microsoft.NET.Sdk;MSTest.Sdk/3.0.0")]
    public void An_allowlisted_sdk_resolves(string sdk)
    {
        string project = Lines($"<Project Sdk=\"{sdk}\">", "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>", "</Project>");

        Assert.Equal([("net8.0", ProjectPath, 2)], Declared(Resolve(project)));
    }

    [Theory]
    [InlineData("Some.Other.Sdk", "Some.Other.Sdk")]
    [InlineData("Some.Other.Sdk/1.0", "Some.Other.Sdk")]
    [InlineData("Microsoft.NET.Sdk;Evil.Sdk", "Evil.Sdk")]
    [InlineData(" Microsoft.NET.Sdk", " Microsoft.NET.Sdk")]
    public void An_sdk_off_the_allowlist_is_refused_naming_it_and_its_place(string attribute, string name)
    {
        string project = Lines($"<Project Sdk=\"{attribute}\">", "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>", "</Project>");

        Assert.Equal(
            $"a.csproj: uses the SDK '{name}' at a.csproj:1, whose targets the gate does not read",
            Refused(Resolve(project)));
    }

    [Fact]
    public void An_Sdk_element_or_an_Import_with_an_Sdk_off_the_allowlist_is_refused_at_its_line()
    {
        string element = Lines("<Project Sdk=\"Microsoft.NET.Sdk\">", "<Sdk Name=\"Foo.Sdk\" />", "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>", "</Project>");
        string import = Lines("<Project Sdk=\"Microsoft.NET.Sdk\">", "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>", "<Import Sdk=\"Bar.Sdk\" Project=\"x.props\" />", "</Project>");

        Assert.Equal("a.csproj: uses the SDK 'Foo.Sdk' at a.csproj:2, whose targets the gate does not read", Refused(Resolve(element)));
        Assert.Equal("a.csproj: uses the SDK 'Bar.Sdk' at a.csproj:3, whose targets the gate does not read", Refused(Resolve(import)));
    }

    [Fact]
    public void An_sdk_off_the_allowlist_in_the_props_is_refused_naming_the_props()
    {
        string props = Lines("<Project Sdk=\"Foo.Sdk\">", "</Project>");

        Assert.Equal(
            "a.csproj: uses the SDK 'Foo.Sdk' at Directory.Build.props:1, whose targets the gate does not read",
            Refused(Resolve(ProjectOf("net10.0"), props)));
    }

    [Fact]
    public void An_sdk_name_in_a_refusal_is_cut_at_the_quoting_cap()
    {
        string name = new('S', 300);
        string project = Lines($"<Project Sdk=\"{name}\">", "<PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>", "</Project>");

        Assert.Equal(
            $"a.csproj: uses the SDK '{Cut(name)}' at a.csproj:1, whose targets the gate does not read",
            Refused(Resolve(project)));
    }
}
