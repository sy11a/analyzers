using Sy11a.Gate;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GeneratedOutputRuleSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0114, generated output not ignored (0010 R-068, S-6, C-13): which <c>.gitignore</c> lines of the head count, the
/// finding on the <c>.gitignore</c> to edit with the line to add, and its fix. The catalog entry, the trigger and the git
/// failures are in <see cref="GeneratedOutputRulesTests"/>.
/// </summary>
public sealed class GeneratedIgnoredRuleTests
{
    private const string Project = "src/App/App.csproj";

    private const string GeneratedDist = "{ \"generatedDirs\": [\"dist\"] }";

    [Theory]
    [InlineData(Project, ".gitignore=*.log\n", Project, "", "src/App/bin/,src/App/obj/")]
    [InlineData(Project, ".gitignore=bin/\nobj/\n", Project, "", "")]
    [InlineData(Project, "src/.gitignore=bin/\nobj/\n", Project, "", "")]
    [InlineData(Project, "", Project, "", "src/App/bin/,src/App/obj/")]
    [InlineData(Project, ".gitignore=bin/\n|src/.gitignore=!bin/\n", Project, "", "src/App/bin/,src/App/obj/")]
    [InlineData("tools/bin/tool.dll", ".gitignore=*.log\n", ".gitignore", "", "tools/bin/")]
    [InlineData("web/package.json", ".gitignore=bin/\nobj/\n", "web/package.json", "", "web/node_modules/")]
    [InlineData(Project + ",vendor/.gitignore", ".gitignore=*.log\n", Project, "", "src/App/bin/,src/App/obj/")]
    [InlineData("web/dist/app.js", ".gitignore=bin/\nobj/\n", ".gitignore", GeneratedDist, "web/dist/")]
    [InlineData("web/dist/app.js", ".gitignore=bin/\nobj/\n", ".gitignore", "", "")]
    public async Task The_rule_fires_on_each_set_directory_no_gitignore_of_the_head_ignoresAsync(string tracked, string blobs, string changed, string gitSection, string subjects)
        => Assert.Equal(subjects, Subjects(await FindingsAsync("SYG0114", Head(tracked, blobs), changed, SettingsOf(gitSection))));

    [Theory]
    [InlineData(Project, ".gitignore=*.log\n", "src/App/bin/", ".gitignore",
        "src/App/bin/ is generated output (src/App/App.csproj builds into it) and no .gitignore of the head ignores it: add the line 'bin/' to .gitignore",
        "printf '%s\\n' 'bin/' >> '.gitignore' && git add -- '.gitignore' && git commit -m 'chore: ignore bin/' -- '.gitignore'")]
    [InlineData(Project, ".gitignore=*.log\n", "src/App/obj/", ".gitignore",
        "add the line 'obj/' to .gitignore",
        "printf '%s\\n' 'obj/' >> '.gitignore' && git add -- '.gitignore' && git commit -m 'chore: ignore obj/' -- '.gitignore'")]
    [InlineData(Project, ".gitignore=*.log", "src/App/bin/", ".gitignore",
        "add the line 'bin/' to .gitignore",
        "printf '\\n%s\\n' 'bin/' >> '.gitignore' && git add -- '.gitignore' && git commit -m 'chore: ignore bin/' -- '.gitignore'")]
    [InlineData(Project, ".gitignore=", "src/App/bin/", ".gitignore", "add the line 'bin/' to .gitignore", "printf '%s\\n' 'bin/' >> '.gitignore' && ")]
    [InlineData(Project, "", "src/App/bin/", ".gitignore", "add the line 'bin/' to .gitignore", "printf '%s\\n' 'bin/' >> '.gitignore' && ")]
    [InlineData(Project, ".gitignore=bin/\n|src/.gitignore=!bin/\n", "src/App/bin/", "src/.gitignore",
        "add the line '/App/bin/' to src/.gitignore",
        "printf '%s\\n' '/App/bin/' >> 'src/.gitignore' && git add -- 'src/.gitignore' && git commit -m ")]
    [InlineData(Project, ".gitignore=bin/\n|src/.gitignore=!bin/\n", "src/App/obj/", ".gitignore", "add the line 'obj/' to .gitignore", "printf '%s\\n' 'obj/' >> '.gitignore' && ")]
    [InlineData("tools/bin/tool.dll", ".gitignore=*.log\n", "tools/bin/", ".gitignore",
        "tools/bin/ is generated output (the head tracks paths under it) and no .gitignore of the head ignores it: add the line 'bin/' to .gitignore",
        "printf '%s\\n' 'bin/' >> '.gitignore' && ")]
    [InlineData("web/package.json", ".gitignore=bin/\nobj/\n", "web/node_modules/", ".gitignore", "add the line 'node_modules/' to .gitignore", "printf '%s\\n' 'node_modules/' >> '.gitignore' && ")]
    public async Task The_finding_names_the_gitignore_to_edit_the_line_to_add_and_the_fixAsync(string tracked, string blobs, string subject, string path, string message, string fix)
    {
        Finding finding = FindingOf(await FindingsAsync("SYG0114", Head(tracked, blobs), ".gitignore"), subject);

        Assert.Equal(path, finding.Path);
        Assert.Contains(message, finding.Message, StringComparison.Ordinal);
        Assert.StartsWith(fix, finding.Details!.FixCommand, StringComparison.Ordinal);
        Assert.EndsWith(" -- " + ShellQuote.Quote(path), finding.Details.FixCommand, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_package_json_that_makes_node_modules_producible_is_namedAsync()
        => Assert.Contains("web/package.json", (await FindingsAsync("SYG0114", Head("web/package.json", string.Empty), ".gitignore"))[0].Message, StringComparison.Ordinal);

    [Fact]
    public async Task The_rule_reads_the_tree_and_every_gitignore_it_listsAsync()
    {
        FakeGitReader git = Head(Project + ",vendor/.gitignore", ".gitignore=*.log\n");

        _ = await FindingsAsync("SYG0114", git, Project);

        Assert.Equal(["list:head", "read:head:.gitignore", "read:head:vendor/.gitignore"], git.Reads.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }
}
