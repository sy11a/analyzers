using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The class of a path (0010 R-050, R-051, R-053): text, test, build or CI, and code. The files that ship under
/// <c>src/</c> are code and not build.
/// </summary>
public sealed class PathClassesTests
{
    private static readonly string[] _none = [];

    private static readonly string[] _extra = ["generated/**", "*.rst"];

    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/x.png")]
    [InlineData("docs/cases/0010/spec.md")]
    [InlineData("src/Foo/NOTES.md")]
    [InlineData("LICENSE")]
    [InlineData("LICENSE.txt")]
    public void A_text_path_is_text(string path)
    {
        Assert.True(PathClasses.IsText(path, _none));
        Assert.False(PathClasses.IsCode(path, _none));
    }

    [Theory]
    [InlineData("src/Program.cs")]
    [InlineData("generated/a.cs")]
    [InlineData("sub/LICENSE")]
    public void A_path_that_is_no_text_path_is_not_text(string path)
        => Assert.False(PathClasses.IsText(path, _none));

    [Fact]
    public void An_extra_glob_of_the_settings_makes_a_path_text()
    {
        Assert.True(PathClasses.IsText("generated/a.cs", _extra));
        Assert.True(PathClasses.IsText("guide.rst", _extra));
        Assert.False(PathClasses.IsText("generated/a.cs", _none));
        Assert.False(PathClasses.IsText("src/a.cs", _extra));
        Assert.False(PathClasses.IsCode("generated/a.cs", _extra));
    }

    [Fact]
    public void A_list_of_extra_globs_that_is_not_there_is_refused()
    {
        _ = Assert.Throws<ArgumentNullException>(static () => PathClasses.IsText("README.md", null!));
        _ = Assert.Throws<ArgumentNullException>(static () => PathClasses.IsCode("src/a.cs", null!));
    }

    [Theory]
    [InlineData("tests/X/a.cs")]
    [InlineData("tests/a.cs")]
    [InlineData("src/Foo.Tests/a.cs")]
    [InlineData("src/A.Tests.cs")]
    [InlineData("test/a.cs")]
    [InlineData("src/x/test/a.cs")]
    [InlineData("tests/README.md")]
    public void A_test_path_is_test(string path)
    {
        Assert.True(PathClasses.IsTest(path));
        Assert.False(PathClasses.IsCode(path, _none));
    }

    [Theory]
    [InlineData("src/A/B.cs")]
    [InlineData("src/Latest/a.cs")]
    [InlineData("src/Tests.cs")]
    public void A_source_path_is_not_test(string path)
        => Assert.False(PathClasses.IsTest(path));

    [Theory]
    [InlineData(".github/workflows/x.yml")]
    [InlineData("Directory.Packages.props")]
    [InlineData("Directory.Build.props")]
    [InlineData("tools/x")]
    [InlineData("scripts/x")]
    [InlineData("eng/x")]
    [InlineData("architecture.yaml")]
    [InlineData("NuGet.config")]
    [InlineData("global.json")]
    [InlineData("Sy11a.Analyzers.slnx")]
    [InlineData(".config/dotnet-tools.json")]
    [InlineData("nuget.config")]
    [InlineData("NuGet.Config")]
    [InlineData("release-please-config.json")]
    [InlineData(".release-please-manifest.json")]
    [InlineData(".release-please/config.json")]
    [InlineData(".gitignore")]
    [InlineData(".editorconfig")]
    public void A_build_or_CI_path_is_build(string path)
    {
        Assert.True(PathClasses.IsBuildOrCi(path));
        Assert.False(PathClasses.IsCode(path, _none));
    }

    [Theory]
    [InlineData("src/A/A.csproj")]
    [InlineData("src/A/build/A.targets")]
    [InlineData("src/A/buildTransitive/x.props")]
    [InlineData("src/A/buildTransitive/deep/y.txt")]
    [InlineData("src/Sy11a.Analyzers/build/Sy11a.Analyzers.props")]
    [InlineData("src/Sy11a.Analyzers/Sy11a.SdkHelper.props")]
    [InlineData("src/Directory.Build.props")]
    public void A_file_that_ships_under_src_is_code_and_not_build(string path)
    {
        Assert.False(PathClasses.IsBuildOrCi(path));
        Assert.True(PathClasses.IsCode(path, _none));
    }

    [Fact]
    public void A_props_file_under_a_build_directory_of_src_is_code_and_not_build()
    {
        Assert.False(PathClasses.IsBuildOrCi("src/X/build/Y.props"));
        Assert.True(PathClasses.IsCode("src/X/build/Y.props", _none));
    }

    [Fact]
    public void A_path_the_settings_add_as_text_is_text_and_not_build_even_when_a_build_glob_matches()
    {
        string[] extra = [".github/**"];

        Assert.True(PathClasses.IsBuildOrCi(".github/README.txt"));
        Assert.True(PathClasses.IsText(".github/README.txt", extra));
        Assert.False(PathClasses.IsBuildOrCi(".github/README.txt", extra));
        Assert.False(PathClasses.IsNeutral(".github/README.txt", extra));
        Assert.False(PathClasses.IsCode(".github/README.txt", extra));
    }

    [Theory]
    [InlineData(".lean-worker/profiles.json")]
    [InlineData(".claude/settings.json")]
    [InlineData(".lean-worker/x")]
    [InlineData(".claude/x")]
    public void An_agent_configuration_path_is_neutral_and_neither_build_nor_code(string path)
    {
        Assert.True(PathClasses.IsNeutral(path, _none));
        Assert.False(PathClasses.IsBuildOrCi(path));
        Assert.False(PathClasses.IsCode(path, _none));
        Assert.False(PathClasses.IsText(path, _none));
        Assert.False(PathClasses.IsTest(path));
    }

    [Theory]
    [InlineData(".lean-worker/project.md")]
    [InlineData(".claude/notes.md")]
    public void An_agent_configuration_markdown_file_is_text_and_not_neutral(string path)
    {
        Assert.True(PathClasses.IsText(path, _none));
        Assert.False(PathClasses.IsNeutral(path, _none));
        Assert.False(PathClasses.IsCode(path, _none));
    }

    [Fact]
    public void A_path_that_is_not_agent_configuration_is_not_neutral()
    {
        Assert.False(PathClasses.IsNeutral("src/a.cs", _none));
        Assert.False(PathClasses.IsNeutral(".github/x.yml", _none));
    }

    [Fact]
    public void A_null_argument_to_the_neutral_check_is_refused()
    {
        _ = Assert.Throws<ArgumentNullException>(static () => PathClasses.IsNeutral(null!, _none));
        _ = Assert.Throws<ArgumentNullException>(static () => PathClasses.IsNeutral(".claude/x", null!));
    }

    [Fact]
    public void A_project_file_outside_src_is_build_even_when_it_looks_like_a_shipped_one()
    {
        Assert.True(PathClasses.IsBuildOrCi("other/A/A.csproj"));
        Assert.True(PathClasses.IsBuildOrCi("other/A/build/x.props"));
        Assert.True(PathClasses.IsBuildOrCi("tools/buildTransitive/x.props"));
        Assert.False(PathClasses.IsBuildOrCi("src/A/B.cs"));
    }

    [Theory]
    [InlineData("tests/X/X.csproj")]
    [InlineData("tests/A/build/x.props")]
    public void A_test_project_file_is_test_and_neither_build_nor_code(string path)
    {
        Assert.True(PathClasses.IsTest(path));
        Assert.False(PathClasses.IsBuildOrCi(path));
        Assert.False(PathClasses.IsNeutral(path, _none));
        Assert.False(PathClasses.IsCode(path, _none));
    }

    [Fact]
    public void A_props_file_in_agent_configuration_is_build_and_not_neutral()
    {
        Assert.True(PathClasses.IsBuildOrCi(".lean-worker/x.props"));
        Assert.False(PathClasses.IsNeutral(".lean-worker/x.props", _none));
        Assert.False(PathClasses.IsCode(".lean-worker/x.props", _none));
    }

    [Fact]
    public void A_source_file_is_code()
    {
        Assert.True(PathClasses.IsCode("src/A/B.cs", _none));
        Assert.False(PathClasses.IsCode("tools/run.sh", _none));
        Assert.True(PathClasses.IsBuildOrCi("tools/run.sh"));
    }

    [Theory]
    [InlineData("./docs-extra/**")]
    [InlineData("/docs-extra/**")]
    [InlineData("docs-extra/**")]
    public void An_extra_text_glob_with_a_leading_dot_slash_or_slash_is_normalised(string glob)
    {
        Assert.True(PathClasses.IsText("docs-extra/a.txt", [glob]));
        Assert.False(PathClasses.IsCode("docs-extra/a.txt", [glob]));
        Assert.False(PathClasses.IsText("other/a.txt", [glob]));
    }

    [Fact]
    public void A_null_path_is_refused()
    {
        _ = Assert.Throws<ArgumentNullException>(static () => PathClasses.IsText(null!, _none));
        _ = Assert.Throws<ArgumentNullException>(static () => PathClasses.IsTest(null!));
        _ = Assert.Throws<ArgumentNullException>(static () => PathClasses.IsBuildOrCi(null!));
        _ = Assert.Throws<ArgumentNullException>(static () => PathClasses.IsCode(null!, _none));
    }
}
