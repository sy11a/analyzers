using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The literal import the evaluated-files walk follows (issue #971): an <c>Import</c> with no <c>Sdk</c> attribute whose
/// <c>Project</c> names one tracked file of the tree exactly — a literal relative path, or the importing file's own directory
/// through the exact <c>$(MSBuildThisFileDirectory)</c> token followed by one. Every other spelling — a property, a property
/// function, a wildcard, a rooted path, a drive, and the spellings Windows normalizes away (<c>\</c> or <c>:</c> anywhere, a
/// name ending in <c>.</c> or a space) — is none, and the walk refuses it as an import the gate does not read. The
/// <c>Condition</c> is admitted when it neither mentions <c>TargetFramework</c> nor names a watched property; the projects
/// read's flatten (<c>ProjectsRestOf</c>, issue #986 review r34 M1) narrows the admission to the one condition provably true
/// at the head: absent, or exactly <c>Exists('&lt;the same path&gt;')</c>. The target rest a cross-project write names its
/// target by (<c>TargetRest</c>, issue #993) is the same shape, with the one difference that a single <c>/</c> right after the
/// token is dropped, and with the item list (<c>@(</c>) refused as an expansion MSBuild performs (review r40). Pure: no file,
/// no git.
/// </summary>
public sealed class LiteralImportTests
{
    private static MsBuildImport Import(string? project, string? condition = null, bool hasSdk = false, string[]? parts = null)
    {
        return new(
            "Directory.Build.targets",
            2,
            Order: 1,
            Project: project,
            Conditioned: condition is not null,
            Condition: condition,
            ConditionParts: parts ?? (condition is null ? [] : [condition]),
            HasSdk: hasSdk);
    }

    // ---- the rest the walk resolves

    [Theory]
    [InlineData("a.targets", "a.targets")]
    [InlineData("src/a/a.targets", "src/a/a.targets")]
    [InlineData("../shared/shared.targets", "../shared/shared.targets")]
    [InlineData("$(MSBuildThisFileDirectory)a.targets", "a.targets")]
    [InlineData("$(MSBuildThisFileDirectory)../shared/shared.targets", "../shared/shared.targets")]
    public void A_literal_relative_path_is_the_rest_the_walk_resolves(string project, string rest)
        => Assert.Equal(rest, LiteralImport.RestOf(Import(project)));

    [Fact]
    public void The_token_is_cut_as_it_is_written_and_another_case_is_no_token()
    {
        Assert.Null(LiteralImport.RestOf(Import("$(msbuildthisfiledirectory)a.targets")));
        Assert.Null(LiteralImport.RestOf(Import("$(MSBuildThisFileDirectory )a.targets")));
    }

    [Fact]
    public void The_token_alone_names_nothing()
        => Assert.Null(LiteralImport.RestOf(Import("$(MSBuildThisFileDirectory)")));

    [Theory]
    [InlineData("$(MSBuildProjectDirectory)/a.targets")]
    [InlineData("$(MSBuildThisFileDirectory)/a.targets")]
    [InlineData("$(SomeProperty)a.targets")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('a.targets', '$(MSBuildThisFileDirectory)../'))")]
    [InlineData("$([System.IO.Path]::Combine('a', 'b.targets'))")]
    public void A_property_or_a_function_is_no_literal_rest(string project)
        => Assert.Null(LiteralImport.RestOf(Import(project)));

    [Theory]
    [InlineData("a*.targets")]
    [InlineData("*.targets")]
    [InlineData("a?.targets")]
    [InlineData("src/*/a.targets")]
    public void A_wildcard_is_no_literal_rest(string project)
        => Assert.Null(LiteralImport.RestOf(Import(project)));

    [Theory]
    [InlineData("/a.targets")]
    [InlineData("/src/a.targets")]
    [InlineData("\\a.targets")]
    [InlineData("C:/a.targets")]
    [InlineData("C:\\a.targets")]
    public void A_rooted_or_a_driven_path_is_no_literal_rest(string project)
        => Assert.Null(LiteralImport.RestOf(Import(project)));

    [Fact]
    public void An_empty_project_is_no_literal_rest()
        => Assert.Null(LiteralImport.RestOf(Import(string.Empty)));

    [Fact]
    public void An_import_without_a_Project_is_no_literal_rest()
        => Assert.Null(LiteralImport.RestOf(Import(project: null)));

    [Fact]
    public void An_import_that_carries_an_Sdk_attribute_is_no_literal_rest()
        => Assert.Null(LiteralImport.RestOf(Import("a.targets", hasSdk: true)));

    // ---- the spellings Windows normalizes away (issue #971)

    // Win32 reads `\` as a separator and strips from each name its trailing
    // run of `.` and space, so a hostile tree can track both twins and leave
    // the gate reading the inert one while the Windows build imports the
    // other: the rest that carries such a spelling is no rest at all, and the
    // import stays the one the gate does not read.

    [Theory]
    [InlineData("sub\\x.targets")]
    [InlineData("a\\b\\c.props")]
    [InlineData("sub\\x.props")]
    public void A_rest_that_carries_a_backslash_is_no_literal_rest(string project)
        => Assert.Null(LiteralImport.RestOf(Import(project)));

    [Theory]
    [InlineData("a:b.props")]
    [InlineData("sub/a:b.props")]
    [InlineData("a:b/c.props")]
    public void A_rest_that_carries_a_colon_is_no_literal_rest(string project)
        => Assert.Null(LiteralImport.RestOf(Import(project)));

    [Theory]
    [InlineData("x.props.")]
    [InlineData("x.props ")]
    [InlineData("...")]
    [InlineData("sub./x.props")]
    [InlineData("sub /x.props")]
    [InlineData("sub/x.props.")]
    public void A_rest_that_carries_a_name_Windows_strips_is_no_literal_rest(string project)
        => Assert.Null(LiteralImport.RestOf(Import(project)));

    // The `.` and `..` relatives alone are admitted with their trailing dot:
    // Windows keeps them verbatim, git cannot track them as names, and the
    // documented `../` idiom walks on them.

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("./x.props")]
    [InlineData("../x.props")]
    [InlineData(".//x.props")]
    [InlineData("../../x.props")]
    public void The_dot_relatives_are_admitted_as_they_are_written(string project)
        => Assert.Equal(project, LiteralImport.RestOf(Import(project)));

    [Fact]
    public void The_token_before_a_dot_relative_is_cut_and_the_relative_stays()
    {
        Assert.Equal("..", LiteralImport.RestOf(Import("$(MSBuildThisFileDirectory)..")));
        Assert.Equal("../x.props", LiteralImport.RestOf(Import("$(MSBuildThisFileDirectory)../x.props")));
        Assert.Equal("./x.props", LiteralImport.RestOf(Import("$(MSBuildThisFileDirectory)./x.props")));
    }

    // ---- the condition

    [Theory]
    [InlineData("'$(Prop)' == 'true'")]
    [InlineData("'$(Prop)' == 'true' AND '$(Other)' == 'false'")]
    [InlineData("'$(Prop.Trim())' == 'true'")]
    [InlineData("Exists('a.targets')")]
    [InlineData("!Exists('a.targets')")]
    [InlineData("'$(Sy11aSelfPolicyApplies)' == 'true'")]
    public void A_condition_that_names_no_watched_property_is_admitted(string condition)
        => Assert.Equal("a.targets", LiteralImport.RestOf(Import("a.targets", condition)));

    [Fact]
    public void An_import_without_a_condition_is_admitted()
        => Assert.Equal("a.targets", LiteralImport.RestOf(Import("a.targets")));

    [Theory]
    [InlineData("'$(TargetFramework)' == 'net10.0'")]
    [InlineData("'$(targetframework)' == 'net10.0'")]
    [InlineData("'$(TargetFrameworks)' == 'net10.0'")]
    [InlineData("'$(Prop)' == 'TargetFramework'")]
    public void A_condition_that_mentions_the_framework_is_refused(string condition)
        => Assert.Null(LiteralImport.RestOf(Import("a.targets", condition)));

    [Theory]
    [InlineData("'$(CustomAfterMicrosoftCommonTargets)' == 'x'")]
    [InlineData("'$(customafterMicrosoftCommonTargets)' == 'x'")]
    [InlineData("'$(DirectoryBuildPropsPath)' == 'x'")]
    [InlineData("'$(BaseIntermediateOutputPath)' == 'x'")]
    [InlineData("'$(TargetFrameworkVersion)' == 'x'")]
    public void A_condition_that_names_a_watched_property_is_refused(string condition)
        => Assert.Null(LiteralImport.RestOf(Import("a.targets", condition)));

    [Theory]
    [InlineData("'$(Prop' == 'true'")]
    [InlineData("'$()' == 'true'")]
    [InlineData("'$(Prop Sub)' == 'true'")]
    public void A_condition_whose_reference_is_no_plain_name_is_refused(string condition)
        => Assert.Null(LiteralImport.RestOf(Import("a.targets", condition)));

    // ---- the condition the projects read's flatten may splice under (issue #986, review r34 M1)

    // `ProjectsRestOf` narrows `RestOf`'s admission to the one condition that is provably true at the head: absent, or
    // exactly `Exists('<the path the Project attribute names>')` — the single and the double quote both, and the token
    // included, for the comparison is against the Project value as written. Every other condition answers null: the
    // import stays an import the resolver refuses as before the flatten followed imports at all.

    [Fact]
    public void The_projects_read_follows_an_import_without_a_condition()
        => Assert.Equal("a.targets", LiteralImport.ProjectsRestOf(Import("a.targets")));

    // A relative `Exists` resolves against the importing file's own directory, the base the Project value resolves
    // against too (review r50 delta, M1: refuted), so the textual same-file test is exact wherever the importing file
    // sits: the anchored and the unanchored spellings are both provable, and the importing file's place changes nothing.

    [Theory]
    [InlineData("$(MSBuildThisFileDirectory)a.targets", "Exists('$(MSBuildThisFileDirectory)a.targets')")]
    [InlineData("$(MSBuildThisFileDirectory)a.targets", "Exists(\"$(MSBuildThisFileDirectory)a.targets\")")]
    public void An_anchored_Exists_of_the_same_path_is_the_one_condition_the_flatten_takes_as_true(string project, string condition)
        => Assert.Equal("a.targets", LiteralImport.ProjectsRestOf(Import(project, condition)));

    [Theory]
    [InlineData("a.targets", "Exists('a.targets')")]
    [InlineData("a.targets", "Exists(\"a.targets\")")]
    public void An_unanchored_relative_Exists_of_the_same_path_is_provable_wherever_the_importing_file_sits(string project, string condition)
    {
        Assert.Equal("a.targets", LiteralImport.ProjectsRestOf(Import(project, condition)));
        Assert.Equal(
            "a.targets",
            LiteralImport.ProjectsRestOf(Import(project, condition) with { Path = "src/a/Directory.Build.targets" }));
    }

    [Theory]
    [InlineData("a.targets", "'$(Prop)' == 'true'")]
    [InlineData("a.targets", "'$(Prop)' == 'true' AND Exists('a.targets')")]
    [InlineData("a.targets", "Exists('b.targets')")]
    [InlineData("a.targets", "Exists(\"b.targets\")")]
    [InlineData("a.targets", "!Exists('a.targets')")]
    [InlineData("a.targets", "Exists( 'a.targets' )")]
    [InlineData("a.targets", "Exists('a.targets', 'x')")]
    [InlineData("a.targets", "Exists('A.TARGETS')")]
    [InlineData("a.targets", "exists('a.targets')")]
    [InlineData("$(MSBuildThisFileDirectory)a.targets", "Exists('a.targets')")]
    [InlineData("$(MSBuildThisFileDirectory)a.targets", "Exists('b.targets')")]
    public void Any_other_condition_is_not_one_the_flatten_may_take_as_true(string project, string condition)
    {
        Assert.Null(LiteralImport.ProjectsRestOf(Import(project, condition)));
        Assert.Null(LiteralImport.ProjectsRestOf(Import(project, condition) with { Path = "src/a/Directory.Build.targets" }));
    }

    // ---- the rest a cross-project write names its target by (issue #993)

    // The target rest is the shape the import's rest is, with one difference:
    // a single `/` right after the exact `$(MSBuildThisFileDirectory)` token
    // is dropped — the token itself ends in the separator, so a value that
    // spells it twice names the same directory the write's file sits in.

    [Theory]
    [InlineData("src/b/b.csproj", "src/b/b.csproj")]
    [InlineData("../b/b.csproj", "../b/b.csproj")]
    [InlineData("$(MSBuildThisFileDirectory)src/b/b.csproj", "src/b/b.csproj")]
    [InlineData("$(MSBuildThisFileDirectory)/src/b/b.csproj", "src/b/b.csproj")]
    public void A_literal_relative_path_is_the_target_rest(string value, string rest)
        => Assert.Equal(rest, LiteralImport.TargetRest(value));

    // An item list is no target rest: the parser reads the text as a
    // literal, but MSBuild expands the list, so the file the gate would
    // read is one the build never opens.

    [Theory]
    [InlineData("@(P).csproj")]
    [InlineData("src/@(P).csproj")]
    [InlineData("$(MSBuildThisFileDirectory)@(P).csproj")]
    public void An_item_list_is_no_target_rest(string value)
        => Assert.Null(LiteralImport.TargetRest(value));

    [Fact]
    public void The_token_alone_names_no_target()
        => Assert.Null(LiteralImport.TargetRest("$(MSBuildThisFileDirectory)"));

    // ---- the folded place texts (#1066, #1067)

    [Theory]
    [InlineData("'$(LoadShared)' == 'true'")]
    [InlineData("false")]
    [InlineData("('$(B)' == '2') and ('$(A)' == '1')")]
    [InlineData("('$(G)' == 'g') and (Exists('a.targets'))")]
    [InlineData("(Exists('a.targets')) and (Exists('a.targets'))")]
    public void A_folded_place_text_answers_null_in_the_projects_read(string condition)
        => Assert.Null(LiteralImport.ProjectsRestOf(Import("a.targets", condition)));

    [Fact]
    public void A_lone_Exists_text_from_a_place_stays_provable()
        => Assert.Equal("a.targets", LiteralImport.ProjectsRestOf(Import("a.targets", "Exists('a.targets')")));

    [Fact]
    public void A_conjunction_is_never_provable_even_of_two_Exists_of_the_same_path()
        => Assert.Null(LiteralImport.ProjectsRestOf(Import("a.targets", "(Exists('a.targets')) and (Exists('a.targets'))")));

    // ---- each part alone (review #1090, N1)

    // The part ends in an unclosed reference; the fold's wrapper parenthesis closes it in the joined text, so only
    // the per-part check refuses it. The joined-only check would admit this import.
    [Fact]
    public void A_part_ending_in_an_unclosed_reference_is_refused_though_the_joined_text_reads_closed()
    {
        MsBuildImport import = Import(
            "a.targets",
            "($(Foo) and (Exists('a.targets'))",
            parts: ["$(Foo", "Exists('a.targets')"]);

        Assert.Null(LiteralImport.RestOf(import));
    }

    [Fact]
    public void A_group_part_with_an_unclosed_reference_is_refused_whatever_follows_it()
    {
        MsBuildImport import = Import(
            "a.targets",
            "('$(Foo' == 'x') and (Exists('a.targets'))",
            parts: ["'$(Foo' == 'x'", "Exists('a.targets')"]);

        Assert.Null(LiteralImport.RestOf(import));
    }

    [Fact]
    public void Two_clean_parts_are_admitted_by_the_walk_yet_never_provable()
    {
        MsBuildImport import = Import(
            "a.targets",
            "('$(G)' == 'g') and (Exists('a.targets'))",
            parts: ["'$(G)' == 'g'", "Exists('a.targets')"]);

        Assert.Equal("a.targets", LiteralImport.RestOf(import));
        Assert.Null(LiteralImport.ProjectsRestOf(import));
    }

    [Fact]
    public void A_part_naming_the_framework_refuses_the_import_though_the_other_part_is_clean()
    {
        MsBuildImport import = Import(
            "a.targets",
            "('$(TargetFramework)' == 'net8.0') and (Exists('a.targets'))",
            parts: ["'$(TargetFramework)' == 'net8.0'", "Exists('a.targets')"]);

        Assert.Null(LiteralImport.RestOf(import));
    }
}
