using Sy11a.Gate;
using static Sy11a.Git.SmallTests.GeneratedOutputRuleSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0115, generated output tracked (0010 R-069, S-6, C-13): the whole head tree on every range, one finding per set
/// directory with its paths, and the <c>git rm -r --cached</c> fix. The catalog entry, the every-range read and the git
/// failure are in <see cref="GeneratedOutputRulesTests"/>.
/// </summary>
public sealed class GeneratedTrackedRuleTests
{
    [Theory]
    [InlineData("src/b/obj/x,TestResults/r.trx,src/a/bin/y,src/b/bin/z,.vs/settings", "", ".vs/,TestResults/,src/a/bin/,src/b/bin/,src/b/obj/")]
    [InlineData("node_modules/foo/bin/x.js,node_modules/foo/index.js", "", "node_modules/")]
    [InlineData("TestResults/.gitkeep,packages/readme.md", "", "TestResults/,packages/")]
    [InlineData("src/App/App.csproj,web/package.json,src/obj.txt", "", "")]
    [InlineData("README.md,src/Bin/App.dll,src/binaries/a.dll", "", "")]
    [InlineData("web/dist/app.js", "{ \"generatedDirs\": [\"dist\"] }", "web/dist/")]
    [InlineData("web/dist/app.js", "", "")]
    public async Task Each_tracked_set_directory_is_one_finding_in_ordinal_orderAsync(string tracked, string gitSection, string subjects)
        => Assert.Equal(subjects, Subjects(await FindingsAsync("SYG0115", Head(tracked, string.Empty), "README.md", SettingsOf(gitSection))));

    [Theory]
    [InlineData("README.md,src/App/bin/App.dll,src/App/bin/App.pdb,src/App/bin/x/y.json", "src/App/bin/App.dll",
        "src/App/bin/ is generated output and the head tracks 3 paths under it (src/App/bin/App.dll and 2 more): untrack it with git rm -r --cached; the files stay on disk",
        "git rm -r --cached -- 'src/App/bin' && git commit -m 'chore: untrack src/App/bin'")]
    [InlineData("node_modules/foo/bin/x.js,node_modules/foo/index.js", "node_modules/foo/bin/x.js", "node_modules/ is generated output",
        "git rm -r --cached -- 'node_modules' && git commit -m 'chore: untrack node_modules'")]
    [InlineData("obj/project.assets.json", "obj/project.assets.json", "obj/ is generated output",
        "git rm -r --cached -- 'obj' && git commit -m 'chore: untrack obj'")]
    [InlineData("src/My App's/bin/a.dll", "src/My App's/bin/a.dll", "the files stay on disk",
        "git rm -r --cached -- 'src/My App'\\''s/bin' && git commit -m 'chore: untrack src/My App'\\''s/bin'")]
    public async Task The_finding_sits_on_the_first_tracked_path_and_untracks_the_directory_without_a_pathspec_on_the_commitAsync(string tracked, string path, string message, string fix)
    {
        Finding finding = Assert.Single(await FindingsAsync("SYG0115", Head(tracked, string.Empty), "README.md"));

        Assert.Equal((path, fix), (finding.Path, finding.Details!.FixCommand));
        Assert.Contains(message, finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("--only", fix, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_rule_reads_the_tree_alone_on_a_range_with_no_changed_pathAsync()
    {
        FakeGitReader git = Head("bin/a.dll", string.Empty);

        Assert.Equal("bin/", Subjects(await FindingsAsync("SYG0115", git, string.Empty)));
        Assert.Equal(["list:head"], git.Reads);
    }
}
