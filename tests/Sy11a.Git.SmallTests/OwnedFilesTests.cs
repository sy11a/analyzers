using System.Text.Json;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The pure reads of <see cref="OwnedFiles"/> (0010 R-062): release-please paths, version values, the legislator manifest and
/// the version raise.
/// </summary>
public sealed class OwnedFilesTests
{
    private static readonly string[] _fixed = ["CHANGELOG.md", ".release-please-manifest.json", ".release-please/manifest.json"];

    [Fact]
    public void Without_a_config_the_fixed_paths_are_the_answer()
    {
        OwnedFiles.ReleasePleaseOwned owned = OwnedFiles.ReleasePleasePaths(configJson: null);

        Assert.Equal(_fixed, owned.WholeFiles, StringComparer.Ordinal);
        Assert.Equal(_fixed, owned.Paths, StringComparer.Ordinal);
        Assert.Empty(owned.GenericFiles);
        Assert.Empty(owned.WholeGlobs);
        Assert.Empty(owned.GenericGlobs);
    }

    [Fact]
    public void A_config_without_packages_is_the_root_package()
    {
        OwnedFiles.ReleasePleaseOwned owned = OwnedFiles.ReleasePleasePaths(
            "{ \"changelog-path\": \"docs/LOG.md\", \"extra-files\": [\"v.txt\"] }");

        Assert.Contains("docs/LOG.md", owned.WholeFiles, StringComparer.Ordinal);
        Assert.Equal(["v.txt"], owned.GenericFiles, StringComparer.Ordinal);
    }

    [Fact]
    public void A_config_without_packages_or_extras_gives_the_fixed_paths()
        => Assert.Equal(_fixed, OwnedFiles.ReleasePleasePaths("{ \"release-type\": \"simple\" }").WholeFiles, StringComparer.Ordinal);

    [Fact]
    public void The_root_package_splits_extra_files_by_type()
    {
        OwnedFiles.ReleasePleaseOwned owned = OwnedFiles.ReleasePleasePaths(
            "{ \"packages\": { \".\": { \"extra-files\": [\"a/b.txt\", { \"type\": \"json\", \"path\": \"c/d.json\" }, { \"type\": \"generic\", \"path\": \"e.props\" }, { \"path\": \"f.txt\" }] } } }");

        Assert.Equal(_fixed.Concat(["c/d.json"]), owned.WholeFiles, StringComparer.Ordinal);
        Assert.Equal(["a/b.txt", "e.props", "f.txt"], owned.GenericFiles, StringComparer.Ordinal);
        Assert.Equal(_fixed.Concat(["a/b.txt", "c/d.json", "e.props", "f.txt"]), owned.Paths, StringComparer.Ordinal);
    }

    [Fact]
    public void A_package_path_is_joined_to_its_changelog_and_extra_files()
    {
        OwnedFiles.ReleasePleaseOwned owned = OwnedFiles.ReleasePleasePaths(
            "{ \"packages\": { \"src/lib\": { \"changelog-path\": \"docs/CHANGES.md\", \"extra-files\": [\"v.txt\"] } } }");

        Assert.Contains("src/lib/docs/CHANGES.md", owned.WholeFiles, StringComparer.Ordinal);
        Assert.Contains("src/lib/v.txt", owned.GenericFiles, StringComparer.Ordinal);
        Assert.DoesNotContain("src/lib/CHANGELOG.md", owned.Paths, StringComparer.Ordinal);
    }

    [Fact]
    public void A_package_without_a_changelog_path_owns_a_changelog_in_its_directory()
        => Assert.Contains("src/lib/CHANGELOG.md", OwnedFiles.ReleasePleasePaths("{ \"packages\": { \"src/lib\": {} } }").WholeFiles, StringComparer.Ordinal);

    [Fact]
    public void Paths_are_normalised()
    {
        OwnedFiles.ReleasePleaseOwned owned = OwnedFiles.ReleasePleasePaths(
            "{ \"packages\": { \"./src/lib/\": { \"extra-files\": [\"./x.txt\", \".\\\\y.txt\"] } } }");

        Assert.Contains("src/lib/x.txt", owned.GenericFiles, StringComparer.Ordinal);
        Assert.Contains("src/lib/y.txt", owned.GenericFiles, StringComparer.Ordinal);
    }

    [Fact]
    public void A_leading_slash_is_root_relative_inside_a_package()
    {
        OwnedFiles.ReleasePleaseOwned owned = OwnedFiles.ReleasePleasePaths(
            "{ \"packages\": { \"pkg\": { \"extra-files\": [\"/Directory.Build.props\", { \"type\": \"json\", \"path\": \"/meta.json\" }] } } }");

        Assert.Contains("Directory.Build.props", owned.GenericFiles, StringComparer.Ordinal);
        Assert.Contains("meta.json", owned.WholeFiles, StringComparer.Ordinal);
        Assert.DoesNotContain("pkg/Directory.Build.props", owned.Paths, StringComparer.Ordinal);
        Assert.DoesNotContain("pkg/meta.json", owned.Paths, StringComparer.Ordinal);
    }

    [Fact]
    public void A_glob_extra_file_goes_to_the_glob_lists_by_type()
    {
        OwnedFiles.ReleasePleaseOwned owned = OwnedFiles.ReleasePleasePaths(
            "{ \"packages\": { \"pkg\": { \"extra-files\": [{ \"path\": \"**/*.csproj\", \"glob\": true }, { \"type\": \"json\", \"path\": \"*.json\", \"glob\": true }, { \"path\": \"/x/*.txt\", \"glob\": true }] } } }");

        Assert.Equal(["pkg/**/*.csproj", "x/*.txt"], owned.GenericGlobs, StringComparer.Ordinal);
        Assert.Equal(["pkg/*.json"], owned.WholeGlobs, StringComparer.Ordinal);
        Assert.Empty(owned.GenericFiles);
    }

    [Fact]
    public void A_glob_set_to_false_is_a_plain_path()
    {
        OwnedFiles.ReleasePleaseOwned owned = OwnedFiles.ReleasePleasePaths(
            "{ \"extra-files\": [{ \"path\": \"a.txt\", \"glob\": false }] }");

        Assert.Equal(["a.txt"], owned.GenericFiles, StringComparer.Ordinal);
        Assert.Empty(owned.GenericGlobs);
    }

    [Fact]
    public void The_extra_files_and_the_changelog_path_of_the_root_are_defaults_for_the_packages()
    {
        OwnedFiles.ReleasePleaseOwned owned = OwnedFiles.ReleasePleasePaths(
            "{ \"changelog-path\": \"LOG.md\", \"extra-files\": [\"v.txt\"], \"packages\": { \"a\": {}, \"b\": { \"changelog-path\": \"B.md\", \"extra-files\": [\"own.txt\"] } } }");

        Assert.Contains("a/LOG.md", owned.WholeFiles, StringComparer.Ordinal);
        Assert.Contains("a/v.txt", owned.GenericFiles, StringComparer.Ordinal);
        Assert.Contains("b/B.md", owned.WholeFiles, StringComparer.Ordinal);
        Assert.Contains("b/own.txt", owned.GenericFiles, StringComparer.Ordinal);
        Assert.DoesNotContain("b/v.txt", owned.Paths, StringComparer.Ordinal);
        Assert.DoesNotContain("b/LOG.md", owned.Paths, StringComparer.Ordinal);
    }

    [Fact]
    public void The_lists_hold_no_duplicate()
    {
        OwnedFiles.ReleasePleaseOwned owned = OwnedFiles.ReleasePleasePaths(
            "{ \"extra-files\": [\"v.txt\", \"./v.txt\", { \"type\": \"json\", \"path\": \"CHANGELOG.md\" }] }");

        _ = Assert.Single(owned.GenericFiles);
        _ = Assert.Single(owned.Paths, static path => string.Equals(path, "v.txt", StringComparison.Ordinal));
        _ = Assert.Single(owned.WholeFiles, static path => string.Equals(path, "CHANGELOG.md", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{ \"packages\": [] }")]
    [InlineData("{ \"packages\": { \".\": [] } }")]
    [InlineData("{ \"packages\": { \".\": { \"extra-files\": {} } } }")]
    [InlineData("{ \"packages\": { \".\": { \"extra-files\": [1] } } }")]
    [InlineData("{ \"packages\": { \".\": { \"extra-files\": [{ \"type\": \"json\" }] } } }")]
    [InlineData("{ \"packages\": { \".\": { \"changelog-path\": 3 } } }")]
    [InlineData("{ \"packages\": { \".\": { \"extra-files\": [\"\"] } } }")]
    [InlineData("{ \"packages\": { \".\": { \"extra-files\": [{ \"path\": \"a\", \"glob\": \"yes\" }] } } }")]
    [InlineData("{ \"packages\": { \".\": { \"extra-files\": [{ \"path\": \"a\", \"type\": 3 }] } } }")]
    public void A_config_of_a_wrong_shape_is_a_JsonException(string json)
        => Assert.ThrowsAny<JsonException>(() => OwnedFiles.ReleasePleasePaths(json));

    [Fact]
    public void A_config_that_is_no_JSON_throws()
        => Assert.ThrowsAny<JsonException>(() => OwnedFiles.ReleasePleasePaths("{ not json"));

    [Fact]
    public void VersionValues_lists_each_Version_element_and_ignores_PackageVersion()
    {
        IReadOnlyList<string> values = OwnedFiles.VersionValues(
            "<Project><PropertyGroup><Version>1.2.3</Version><PackageVersion>9.9.9</PackageVersion><Version>2.0</Version></PropertyGroup></Project>");

        Assert.Equal(["1.2.3", "2.0"], values, StringComparer.Ordinal);
    }

    [Fact]
    public void VersionValues_reads_the_element_in_any_case_as_MSBuild_does()
    {
        IReadOnlyList<string> values = OwnedFiles.VersionValues(
            "<Project><PropertyGroup><version>1.2.3</version><VERSION Condition=\"true\">2.0</VERSION><versionprefix>9.9</versionprefix></PropertyGroup></Project>");

        Assert.Equal(["1.2.3", "2.0"], values, StringComparer.Ordinal);
    }

    [Fact]
    public void VersionValues_of_no_text_is_empty()
        => Assert.Empty(OwnedFiles.VersionValues(text: null));

    [Fact]
    public void Manifest_of_no_text_holds_nothing()
    {
        OwnedFiles.LegislatorManifest manifest = OwnedFiles.Manifest(json: null);

        Assert.Empty(manifest.OwnedFiles);
        Assert.Null(manifest.Version);
    }

    [Fact]
    public void Manifest_reads_the_owned_files_and_the_version()
    {
        OwnedFiles.LegislatorManifest manifest = OwnedFiles.Manifest(
            "{ \"legislatorVersion\": \"1.4.0\", \"ownedFiles\": [\"./AGENTS.md\", \"docs/ai/rules.md\"] }");

        Assert.Equal(["AGENTS.md", "docs/ai/rules.md"], manifest.OwnedFiles, StringComparer.Ordinal);
        Assert.Equal("1.4.0", manifest.Version);
    }

    [Fact]
    public void Manifest_reads_an_integer_version_as_its_text()
        => Assert.Equal("24", OwnedFiles.Manifest("{ \"legislatorVersion\": 24 }").Version);

    [Fact]
    public void Manifest_without_the_keys_holds_nothing()
    {
        OwnedFiles.LegislatorManifest manifest = OwnedFiles.Manifest("{}");

        Assert.Empty(manifest.OwnedFiles);
        Assert.Null(manifest.Version);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{ \"ownedFiles\": {} }")]
    [InlineData("{ \"ownedFiles\": [1] }")]
    [InlineData("{ \"legislatorVersion\": 1.5 }")]
    [InlineData("{ \"legislatorVersion\": -2 }")]
    [InlineData("{ \"legislatorVersion\": true }")]
    [InlineData("{ nope")]
    public void Manifest_of_a_wrong_shape_throws(string json)
        => Assert.ThrowsAny<JsonException>(() => OwnedFiles.Manifest(json));

    [Theory]
    [InlineData(null, "1.0.0", false)]
    [InlineData("1.4.0", "1.4.0", false)]
    [InlineData("1.4.0", "1.5.0", true)]
    [InlineData("1.5.0", "1.4.0", false)]
    [InlineData("v1.4.0", "v1.5.0", true)]
    [InlineData("1.4.0", "v1.5.0", true)]
    [InlineData("1.9.0", "1.10.0", true)]
    [InlineData("24", "25", true)]
    [InlineData("25", "24", false)]
    [InlineData("24", "24", false)]
    [InlineData("9", "10", true)]
    [InlineData("1", "1.1", true)]
    [InlineData("2", "1.9", false)]
    [InlineData("1.0", "1", false)]
    [InlineData("1.5", "2", true)]
    public void IsVersionRaise_compares_the_versions(string? baseVersion, string? headVersion, bool expected)
        => Assert.Equal(expected, OwnedFiles.IsVersionRaise(baseVersion, headVersion));

    [Theory]
    [InlineData("1.4.0", "next")]
    [InlineData("1.4.0", null)]
    [InlineData("next", "1.5.0")]
    public void IsVersionRaise_of_an_unparsable_version_is_null(string baseVersion, string? headVersion)
        => Assert.Null(OwnedFiles.IsVersionRaise(baseVersion, headVersion));

    [Fact]
    public void IsVersion_accepts_an_integer_and_a_dotted_version()
    {
        Assert.True(OwnedFiles.IsVersion("24"));
        Assert.True(OwnedFiles.IsVersion("1.2"));
        Assert.False(OwnedFiles.IsVersion("-1"));
    }

    [Fact]
    public void IsVersion_accepts_a_leading_v_only_on_a_version()
    {
        Assert.True(OwnedFiles.IsVersion("v1.2.3"));
        Assert.False(OwnedFiles.IsVersion("next"));
        Assert.False(OwnedFiles.IsVersion(null));
    }

    [Fact]
    public void AnnotatedRegion_holds_inline_marker_lines_only()
    {
        IReadOnlyList<string> region = OwnedFiles.AnnotatedRegion(
            "<Project>\r\n  <Version>1.0.0</Version> <!-- x-release-please-version -->\r\n  <PackageDownload Include=\"x\" />\r\n</Project>");

        Assert.Equal(["  <Version>1.0.0</Version> <!-- x-release-please-version -->"], region, StringComparer.Ordinal);
    }

    [Fact]
    public void AnnotatedRegion_holds_the_block_lines_with_their_markers()
    {
        IReadOnlyList<string> region = OwnedFiles.AnnotatedRegion(
            "a\n// x-release-please-start-version\nv = 1\nw = 2\n// x-release-please-end\nb");

        Assert.Equal(["// x-release-please-start-version", "v = 1", "w = 2", "// x-release-please-end"], region, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("major")]
    [InlineData("minor")]
    [InlineData("patch")]
    [InlineData("date")]
    [InlineData("version-date")]
    public void AnnotatedRegion_keeps_a_block_open_on_an_inline_line_of_every_scope(string scope)
    {
        // The generic updater tests the inline marker first, and inside a block it never looks for the end marker of that line.
        IReadOnlyList<string> region = OwnedFiles.AnnotatedRegion(
            "// x-release-please-start-version\nv = 1 // x-release-please-" + scope + "\nw = 2\n// x-release-please-end\nb");

        Assert.Equal(
            ["// x-release-please-start-version", "v = 1 // x-release-please-" + scope, "w = 2", "// x-release-please-end"],
            region,
            StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("date")]
    [InlineData("version-date")]
    [InlineData("version")]
    public void AnnotatedRegion_refuses_an_inline_line_that_also_holds_the_end_marker(string scope)
    {
        _ = Assert.Throws<FormatException>(() => OwnedFiles.AnnotatedRegion(
            "// x-release-please-start-version\nv = 1 // x-release-please-" + scope + " x-release-please-end\nw = 2\n// x-release-please-end"));
    }

    [Theory]
    [InlineData("date")]
    [InlineData("version-date")]
    [InlineData("minor")]
    public void AnnotatedRegion_refuses_an_inline_line_that_also_holds_a_start_marker(string scope)
    {
        _ = Assert.Throws<FormatException>(() => OwnedFiles.AnnotatedRegion(
            "v = 1 // x-release-please-" + scope + " x-release-please-start-version\nw = 2\n// x-release-please-end"));
    }

    [Theory]
    [InlineData("date")]
    [InlineData("version-date")]
    public void AnnotatedRegion_refuses_a_block_whose_only_end_marker_sits_on_an_inline_line(string scope)
    {
        // release-please never reads that end marker, so it leaves the block open to the end of the text; the check cannot
        // call the block closed either.
        _ = Assert.Throws<FormatException>(() => OwnedFiles.AnnotatedRegion(
            "// x-release-please-start-version\nv = 1 // x-release-please-" + scope + " x-release-please-end"));
    }

    [Fact]
    public void AnnotatedRegion_refuses_an_inline_end_line_outside_a_block()
        => Assert.Throws<FormatException>(() => OwnedFiles.AnnotatedRegion("a\nv = 1 // x-release-please-date x-release-please-end\nb"));

    [Fact]
    public void AnnotatedRegion_refuses_a_line_with_a_start_and_an_end_marker()
        => Assert.Throws<FormatException>(() => OwnedFiles.AnnotatedRegion("// x-release-please-start-version x-release-please-end\nv = 1"));

    [Theory]
    [InlineData("// x-release-please-start-version-date\nv = 1")]
    [InlineData("// x-release-please-start-date\nv = 1 // x-release-please-date")]
    public void AnnotatedRegion_refuses_a_block_release_please_leaves_open_to_the_end_of_the_text(string text)
        => Assert.Throws<FormatException>(() => OwnedFiles.AnnotatedRegion(text));

    [Fact]
    public void AnnotatedRegion_reads_a_start_marker_with_an_unknown_scope_as_a_marker_line_only()
    {
        // release-please opens no block on `start-foo`, so the lines after it are not annotated.
        IReadOnlyList<string> region = OwnedFiles.AnnotatedRegion("// x-release-please-start-foo\nv = 1");

        Assert.Equal(["// x-release-please-start-foo"], region, StringComparer.Ordinal);
    }

    [Fact]
    public void AnnotatedRegion_of_no_text_is_empty()
        => Assert.Empty(OwnedFiles.AnnotatedRegion(text: null));

    [Theory]
    [InlineData("// x-release-please-start-version\nv = 1")]
    [InlineData("v = 1\n// x-release-please-end")]
    [InlineData("// x-release-please-start-version\n// x-release-please-start-major\n// x-release-please-end")]
    public void AnnotatedRegion_of_unbalanced_markers_throws(string text)
        => Assert.Throws<FormatException>(() => OwnedFiles.AnnotatedRegion(text));

    [Fact]
    public void MarkerLines_lists_the_lines_that_hold_a_marker_even_when_unbalanced()
    {
        IReadOnlyList<string> lines = OwnedFiles.MarkerLines("a\n// x-release-please-start-version\nv = 1");

        Assert.Equal(["// x-release-please-start-version"], lines, StringComparer.Ordinal);
        Assert.Empty(OwnedFiles.MarkerLines(text: null));
    }
}
