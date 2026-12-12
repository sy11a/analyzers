using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The read of <c>.vscode/settings.json</c> behind SYG0116 (0010 R-070, C-13): JSON with comments, the globs mapped to
/// <c>true</c>, brace expansion, a glob that hides a directory through an ancestor, and search inheriting files.
/// </summary>
public sealed class EditorExcludesTests
{
    [Theory]
    [InlineData("**/bin", "src/App/bin", true)]
    [InlineData("**/bin", "bin", true)]
    [InlineData("**/bin/**", "src/App/bin", true)]
    [InlineData("**/{bin,obj}", "src/App/obj", true)]
    [InlineData("**/{bin,{obj,out}}", "src/App/out", true)]
    [InlineData("bin", "bin", true)]
    [InlineData("bin", "src/App/bin", false)]
    [InlineData("src", "src/App/bin", true)]
    [InlineData("src/**", "src/App/bin", true)]
    [InlineData("**/Bin", "src/App/bin", false)]
    [InlineData("**/bin", "src/App/bin2", false)]
    [InlineData("./**/bin", "src/App/bin", true)]
    [InlineData("src/*/bin", "src/App/bin", true)]
    [InlineData("src/*/bin", "src/A/B/bin", false)]
    public void A_true_glob_in_files_exclude_hides_the_directory_it_or_an_ancestor_matches(string glob, string directory, bool expected)
    {
        EditorExcludes excludes = EditorExcludes.Parse("{ \"files.exclude\": { \"" + glob + "\": true } }");

        Assert.Equal(expected, excludes.FilesHides(directory));
    }

    [Theory]
    [InlineData("{ \"files.exclude\": { \"**/bin\": false, \"**/obj\": { \"when\": \"$(basename).cs\" } } }", "src/App/bin", false, false)]
    [InlineData("{ \"files.exclude\": { \"**/bin\": false, \"**/obj\": { \"when\": \"$(basename).cs\" } } }", "src/App/obj", false, false)]
    [InlineData("{ \"files.exclude\": { \"**/bin\": true } }", "src/App/bin", true, true)]
    [InlineData("{ \"search.exclude\": { \"**/node_modules\": true } }", "web/node_modules", false, true)]
    [InlineData("{ \"editor.tabSize\": 4 }", "bin", false, false)]
    [InlineData("{\n  // the build\n  \"files.exclude\": { /* both */ \"**/bin\": true, },\n}", "bin", true, true)]
    [InlineData("{ \"files.exclude\": { \"**/{x,y}{x,y}{x,y}{x,y}{x,y}{x,y}{x,y}bin\": true } }", "src/xxxxxxxbin", false, false)]
    [InlineData("{ \"files.exclude\": { \"**/{x,y}{x,y}xxxxxbin\": true } }", "src/xxxxxxxbin", true, true)]
    public void Files_and_search_hide_what_a_true_glob_names_and_search_inherits_files(string text, string directory, bool files, bool search)
    {
        EditorExcludes excludes = EditorExcludes.Parse(text);

        Assert.Equal((files, search), (excludes.FilesHides(directory), excludes.SearchHides(directory)));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("")]
    public void A_text_that_is_no_json_object_is_a_format_exception(string text)
        => Assert.Throws<FormatException>(() => EditorExcludes.Parse(text));
}
