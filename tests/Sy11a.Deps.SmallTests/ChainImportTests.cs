using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The one chain import the gate follows (issue #966): the documented MSBuild idiom that chains a <c>Directory.Build.props</c> or a
/// <c>Directory.Build.targets</c> to the next one above. Both names are the chain and every other spelling is not: another file
/// name, another start directory, the one-argument form, padded blanks, double quotes, mixed case, an import that carries a
/// <c>Condition</c>, an import that carries an <c>Sdk</c> attribute (review r34, n4) and an empty <c>Project</c> all answer null, for
/// the gate reads the files the idiom names and fails closed on the rest. Pure: no file, no git.
/// </summary>
public sealed class ChainImportTests
{
    private const string PropsChain = "$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))";

    private const string TargetsChain = "$([MSBuild]::GetPathOfFileAbove('Directory.Build.targets', '$(MSBuildThisFileDirectory)../'))";

    private static MsBuildImport Import(string? project, bool conditioned = false, bool hasSdk = false)
        => new("Directory.Build.props", 2, Order: 1, Project: project, Conditioned: conditioned, Condition: null, ConditionParts: [], HasSdk: hasSdk);

    [Theory]
    [InlineData(PropsChain, "Directory.Build.props")]
    [InlineData(TargetsChain, "Directory.Build.targets")]
    public void The_two_documented_spellings_are_the_chain_imports(string project, string name)
        => Assert.Equal(name, ChainImport.NameOf(Import(project)));

    [Theory]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Common.props', '$(MSBuildThisFileDirectory)../'))")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Directory.Build.props.bak', '$(MSBuildThisFileDirectory)../'))")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Directory.Build.props.xml', '$(MSBuildThisFileDirectory)../'))")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('directory.build.props', '$(MSBuildThisFileDirectory)../'))")]
    public void Another_file_name_is_not_the_chain(string project)
        => Assert.Null(ChainImport.NameOf(Import(project)));

    [Theory]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)'))")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../../'))")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../sub/'))")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildProjectDirectory)/../'))")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '..'))")]
    public void Another_start_directory_is_not_the_chain(string project)
        => Assert.Null(ChainImport.NameOf(Import(project)));

    [Theory]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Directory.Build.props'))")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Directory.Build.targets'))")]
    public void The_one_argument_form_is_not_the_chain(string project)
        => Assert.Null(ChainImport.NameOf(Import(project)));

    [Theory]
    [InlineData("$([MSBuild]::GetPathOfFileAbove( 'Directory.Build.props', '$(MSBuildThisFileDirectory)../' ))")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../' ) )")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove('Directory.Build.props' , '$(MSBuildThisFileDirectory)../'))")]
    public void Padded_blanks_inside_the_call_are_not_the_chain(string project)
        => Assert.Null(ChainImport.NameOf(Import(project)));

    [Theory]
    [InlineData("$([MSBuild]::GetPathOfFileAbove(\"Directory.Build.props\", \"$(MSBuildThisFileDirectory)../\"))")]
    [InlineData("$([MSBuild]::GetPathOfFileAbove(\"Directory.Build.targets\", \"$(MSBuildThisFileDirectory)../\"))")]
    public void Double_quotes_are_not_the_chain(string project)
        => Assert.Null(ChainImport.NameOf(Import(project)));

    [Theory]
    [InlineData("$([MSBuild]::getPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))")]
    [InlineData("$([msbuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))")]
    [InlineData("$([MSBuild]::GETPATHOFFILEABOVE('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))")]
    public void Another_case_is_not_the_chain(string project)
        => Assert.Null(ChainImport.NameOf(Import(project)));

    [Fact]
    public void An_import_that_carries_a_Condition_is_not_the_chain()
        => Assert.Null(ChainImport.NameOf(Import(PropsChain, conditioned: true)));

    // The SDK form is not this idiom, whatever its Project names (review r34, n4): an Sdk-attribute import resolves to
    // the SDK's own props and targets, so every walk that reads the chain refuses it as a non-chain import.
    [Fact]
    public void An_import_that_carries_an_Sdk_attribute_is_not_the_chain()
        => Assert.Null(ChainImport.NameOf(Import(PropsChain, hasSdk: true)));

    [Fact]
    public void An_empty_Project_is_not_the_chain()
        => Assert.Null(ChainImport.NameOf(Import(string.Empty)));

    [Fact]
    public void An_import_without_a_Project_is_not_the_chain()
        => Assert.Null(ChainImport.NameOf(Import(project: null)));

    // The entity-encoded idiom (#976, review r21): the XML reader decodes the attribute, so the Project text the recognizer sees is
    // the one with real quotes - an `&apos;`, `&#39;` or `&#x27;` spelling is the documented idiom, and `&quot;` (double quotes
    // once decoded) is not.
    [Theory]
    [InlineData("&apos;", "Directory.Build.props")]
    [InlineData("&#39;", "Directory.Build.props")]
    [InlineData("&#x27;", "Directory.Build.targets")]
    public void The_entity_encoded_idiom_read_from_a_parsed_file_is_the_chain(string quote, string name)
    {
        string project = $"$([MSBuild]::GetPathOfFileAbove({quote}{name}{quote}, {quote}$(MSBuildThisFileDirectory)../{quote}))";
        string text = Lines("<Project>", $"<Import Project=\"{project}\" />", "</Project>");

        MsBuildImport import = Assert.Single(MsBuildFile.Read("Directory.Build.props", text).Imports);

        Assert.Equal(name, ChainImport.NameOf(import));
    }

    [Fact]
    public void The_entity_encoded_double_quotes_are_not_the_chain_like_the_literal_ones()
    {
        const string project = "$([MSBuild]::GetPathOfFileAbove(&quot;Directory.Build.props&quot;, &quot;$(MSBuildThisFileDirectory)../&quot;))";
        string text = Lines("<Project>", $"<Import Project=\"{project}\" />", "</Project>");

        MsBuildImport import = Assert.Single(MsBuildFile.Read("Directory.Build.props", text).Imports);

        Assert.Null(ChainImport.NameOf(import));
    }

    [Fact]
    public void An_idiom_with_an_Sdk_attribute_read_from_a_parsed_file_is_not_the_chain()
    {
        string text = Lines("<Project>", $"<Import Sdk=\"Microsoft.NET.Sdk\" Project=\"{PropsChain}\" />", "</Project>");

        MsBuildImport import = Assert.Single(MsBuildFile.Read("Directory.Build.props", text).Imports);

        Assert.True(import.HasSdk);
        Assert.Null(ChainImport.NameOf(import));
    }

    [Fact]
    public void An_idiom_nested_under_a_Target_is_the_chain_and_one_under_a_When_is_an_invalid_place()
    {
        string text = Lines(
            "<Project>",
            "<Choose><When Condition=\"'$(X)' == '1'\">",
            $"<Import Project=\"{PropsChain}\" />",
            "</When></Choose>",
            "<Target Name=\"T\">",
            $"<Import Project=\"{TargetsChain}\" />",
            "</Target>",
            "</Project>");

        MsBuildDocument document = MsBuildFile.Read("Directory.Build.props", text);

        // An Import under a Choose branch is an evaluation error (MSB4067): collected as the invalid place,
        // never as an import.
        MsBuildImport import = Assert.Single(document.Imports);
        Assert.Equal("Directory.Build.targets", ChainImport.NameOf(import));
        MsBuildInvalidPlaceImport invalid = Assert.Single(document.InvalidPlaceImports);
        Assert.Equal("When", invalid.Place);
    }

    [Fact]
    public void The_idiom_read_from_a_parsed_file_is_the_chain_and_a_conditioned_one_is_not()
    {
        string text = Lines(
            "<Project>",
            $"<Import Project=\"{PropsChain}\" />",
            $"<Import Project=\"{TargetsChain}\" Condition=\"'$(X)' == '1'\" />",
            "</Project>");

        MsBuildImport[] imports = [.. MsBuildFile.Read("Directory.Build.props", text).Imports];

        Assert.Equal("Directory.Build.props", ChainImport.NameOf(imports[0]));
        Assert.Null(ChainImport.NameOf(imports[1]));
    }

    // The group's condition folds into the import (the one-fold record): the idiom under a conditioned group
    // is a conditioned import - the conjunction refuses it, so it is not the idiom again - while the same
    // idiom under a plain group (no condition) stays the chain.
    [Fact]
    public void The_idiom_inside_a_conditioned_ImportGroup_is_conditioned_and_is_not_the_chain_again()
    {
        string text = Lines(
            "<Project>",
            "<ImportGroup Condition=\"'$(X)' == '1'\">",
            $"<Import Project=\"{PropsChain}\" />",
            "</ImportGroup>",
            "<ImportGroup>",
            $"<Import Project=\"{TargetsChain}\" />",
            "</ImportGroup>",
            "</Project>");

        MsBuildImport[] imports = [.. MsBuildFile.Read("Directory.Build.props", text).Imports];

        Assert.True(imports[0].Conditioned);
        Assert.Equal("'$(X)' == '1'", imports[0].Condition);
        Assert.Null(ChainImport.NameOf(imports[0]));
        Assert.False(imports[1].Conditioned);
        Assert.Equal("Directory.Build.targets", ChainImport.NameOf(imports[1]));
    }

    private static string Lines(params string[] lines) => string.Join('\n', lines);
}
