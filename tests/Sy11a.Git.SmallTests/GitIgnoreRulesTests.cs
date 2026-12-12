using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GeneratedOutputRuleSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// Whether the <c>.gitignore</c> files of a head ignore a directory, with git's own semantics (0010 R-068, S-6): unanchored
/// and anchored lines, the last match wins, a deeper file overrides a shallower one, an excluded parent cannot be re-included,
/// ordinal case, and the line the SYG0114 fix appends. The files are written as <c>path=text</c> pairs separated by
/// <c>|</c>, shallowest first; <c>GitIgnoreRulesDifferentialTests</c> holds the same answers against git itself.
/// </summary>
public sealed class GitIgnoreRulesTests
{
    // The rules of a head that holds these .gitignore files.
    private static GitIgnoreRules Rules(string files)
    {
        List<GitIgnorePattern> patterns = [];
        foreach (string file in Split(files, '|'))
        {
            int equals = file.IndexOf('=', StringComparison.Ordinal);
            int slash = file[..equals].LastIndexOf('/', StringComparison.Ordinal);
            patterns.AddRange(GitIgnorePattern.Parse(slash < 0 ? string.Empty : file[..slash], file[(equals + 1)..]));
        }

        return new GitIgnoreRules(patterns);
    }

    private static void AssertIgnored(GitIgnoreRules rules, string ignored, string notIgnored)
    {
        Assert.All(Split(ignored, ','), directory => Assert.True(rules.IsIgnoredDirectory(directory), directory + " should be ignored"));
        Assert.All(Split(notIgnored, ','), directory => Assert.False(rules.IsIgnoredDirectory(directory), directory + " should not be ignored"));
    }

    [Theory]
    [InlineData(".gitignore=bin/\n", "bin,src/App/bin,binx/bin", "bin2,src/bin2,src/obj")]
    [InlineData(".gitignore=/bin/\n", "bin", "src/bin")]
    [InlineData(".gitignore=src/bin\n", "src/bin", "a/src/bin")]
    [InlineData(".gitignore=*.log\n", "", "src/App/bin,src/App/obj")]
    [InlineData("", "", "bin")]
    [InlineData(".gitignore=bin/\n!bin/\n", "", "bin,src/bin")]
    [InlineData(".gitignore=!bin/\nbin/\n", "src/bin", "")]
    [InlineData(".gitignore=bin/\n|src/.gitignore=!bin/\n", "tools/bin,bin", "src/App/bin,src/bin")]
    [InlineData("src/.gitignore=bin/\n", "src/App/bin,src/bin", "test/bin,bin")]
    [InlineData("web/.gitignore=/node_modules/\n", "web/node_modules", "node_modules,web/app/node_modules")]
    [InlineData(".gitignore=src/\n!src/App/bin/\n", "src,src/App/bin", "")]
    [InlineData(".gitignore=src/\n|src/App/.gitignore=!bin/\n", "src/App/bin", "")]
    [InlineData(".gitignore=src/*\n!src/App/\n", "src/Lib/bin", "src/App,src/App/bin")]
    [InlineData(".gitignore=bin\n", "src/bin", "")]
    [InlineData(".gitignore=src/**/bin/\n**/obj\n", "src/bin,src/a/b/bin,a/b/obj", "bin")]
    [InlineData(".gitignore=bin/**\n", "", "bin")]
    [InlineData(".gitignore=Bin/\n", "Bin", "bin")]
    public void A_directory_is_ignored_as_git_ignores_it(string files, string ignored, string notIgnored)
        => AssertIgnored(Rules(files), ignored, notIgnored);

    [Theory]
    [InlineData(".gitignore=*.log\n", ".gitignore", "bin/", "src/App/bin", "src/App/obj")]
    [InlineData(".gitignore=bin/\n|src/.gitignore=!bin/\n", ".gitignore", "bin/", "", "src/App/bin")]
    [InlineData(".gitignore=bin/\n|src/.gitignore=!bin/\n", "src/.gitignore", "/App/bin/", "src/App/bin", "src/Lib/bin")]
    [InlineData("", ".gitignore", "bin/", "bin,src/App/bin", "")]
    public void An_appended_line_counts_where_its_file_stands_and_leaves_the_rules_alone(string files, string path, string line, string ignored, string notIgnored)
    {
        GitIgnoreRules rules = Rules(files);

        AssertIgnored(rules.WithAppended(path, line), ignored, notIgnored);
        AssertIgnored(Rules(files), string.Empty, ignored);
        Assert.All(Split(ignored, ','), directory => Assert.Equal(Rules(files).IsIgnoredDirectory(directory), rules.IsIgnoredDirectory(directory)));
    }
}
