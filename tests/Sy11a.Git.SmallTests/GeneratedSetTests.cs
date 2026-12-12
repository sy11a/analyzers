using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;
using Sy11a.Git.Settings;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The generated set of 0010 R-068: its names, the present and the producible directories of a head tree, the paths a
/// directory holds, and the two triggers of SYG0114 and SYG0116 (R-068, R-070, C-13).
/// </summary>
public sealed class GeneratedSetTests
{
    private static readonly IReadOnlySet<string> _builtIn = GeneratedSet.Names(GateSettings.Defaults(GitSettings.Section));

    private static GitChange ChangeOf(string path, char status)
        => new("feature/x", "origin/master", "base", "head", [], [new ChangedPath(path, status)], PullRequest: null);

    [Fact]
    public void The_built_in_set_is_the_seven_names_of_R_068()
    {
        Assert.Equal<string>(["bin", "obj", "publish", "TestResults", "node_modules", ".vs", "packages"], GeneratedSet.BuiltIn, StringComparer.Ordinal);
        Assert.Equal(GeneratedSet.BuiltIn.Order(StringComparer.Ordinal), _builtIn.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void Generated_dirs_add_to_the_built_in_set()
    {
        IReadOnlySet<string> names = GeneratedSet.Names(GitSectionSettings.Load("{ \"generatedDirs\": [\"dist\", \"out\"] }"));

        Assert.Contains("dist", names);
        Assert.Contains("out", names);
        Assert.All(GeneratedSet.BuiltIn, name => Assert.Contains(name, names));
        Assert.Equal(GeneratedSet.BuiltIn.Length + 2, names.Count);
    }

    [Fact]
    public void Set_names_compare_with_case()
    {
        Assert.Contains("bin", _builtIn);
        Assert.DoesNotContain("Bin", _builtIn);
        Assert.DoesNotContain("testresults", _builtIn);
    }

    [Theory]
    [InlineData("present", "README.md,src/App/bin/App.dll,src/App/bin/x/y.json,tools/.vs/a", "", "src/App/bin,tools/.vs")]
    [InlineData("present", "node_modules/foo/bin/x.js,node_modules/foo/obj/y.js", "", "node_modules")]
    [InlineData("present", "bin,src/obj,src/packages.lock.json,src/bin.txt", "", "")]
    [InlineData("present", "src/Bin/App.dll,src/OBJ/x", "", "")]
    [InlineData("present", "web/dist/app.js,web/src/dist.ts", "{ \"generatedDirs\": [\"dist\"] }", "web/dist")]
    [InlineData("present", "web/dist/app.js", "", "")]
    [InlineData("producible", "App.csproj,src/App/App.csproj,src/Lib/Lib.CSPROJ", "", "bin,obj,src/App/bin,src/App/obj,src/Lib/bin,src/Lib/obj")]
    [InlineData("producible", "package.json,web/package.json,web/Package.json,web/package.json.bak", "", "node_modules,web/node_modules")]
    [InlineData("producible", "node_modules/x/package.json,packages/P/P.csproj,web/package.json", "", "web/node_modules")]
    [InlineData("both", "src/b/b.csproj,src/B/B.csproj,src/b/bin/b.dll,publish/app.zip", "", "publish,src/B/bin,src/B/obj,src/b/bin,src/b/obj")]
    public void The_set_directories_of_a_head_are_its_present_and_producible_ones(string kind, string files, string gitSection, string expected)
    {
        IReadOnlySet<string> names = GeneratedSet.Names(GeneratedOutputRuleSupport.SettingsOf(gitSection) ?? GateSettings.Defaults(GitSettings.Section));
        IReadOnlyList<string> head = GeneratedOutputRuleSupport.Split(files, ',');

        IReadOnlyList<string> directories = kind switch
        {
            "present" => GeneratedSet.Present(head, names),
            "producible" => GeneratedSet.Producible(head, names),
            _ => GeneratedSet.PresentOrProducible(head, names),
        };

        // The union is reported in ordinal order; the parts are compared as sets.
        IEnumerable<string> shown = kind is "both" ? directories : directories.Order(StringComparer.Ordinal);
        Assert.Equal(expected, string.Join(',', shown));
    }

    [Fact]
    public void The_paths_under_a_directory_are_its_own_in_ordinal_order()
    {
        IReadOnlyList<string> tracked = GeneratedSet.TrackedUnder(
            "src/App/bin",
            ["src/App/bin/b.dll", "src/App/binx/a.dll", "src/App/bin/A.dll", "src/App/App.csproj", "src/App/bin/sub/c.json"]);

        Assert.Equal<string>(["src/App/bin/A.dll", "src/App/bin/b.dll", "src/App/bin/sub/c.json"], tracked, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(".gitignore", 'M', true)]
    [InlineData("src/.gitignore", 'A', true)]
    [InlineData("src/.gitignore", 'D', true)]
    [InlineData("src/App/App.csproj", 'A', true)]
    [InlineData("src/App/App.CSPROJ", 'M', true)]
    [InlineData("web/package.json", 'M', true)]
    [InlineData("package.json", 'D', true)]
    [InlineData("sy11a-analyzers.json", 'M', true)]
    [InlineData("src/sy11a-analyzers.json", 'M', false)]
    [InlineData(".vscode/settings.json", 'M', false)]
    [InlineData("README.md", 'M', false)]
    [InlineData("src/x.gitignore", 'A', false)]
    [InlineData("web/package.json.bak", 'A', false)]
    [InlineData("web/package-lock.json", 'M', false)]
    public void The_SYG0114_trigger_is_a_gitignore_a_project_file_or_the_settings_file(string path, char status, bool expected)
        => Assert.Equal(expected, GeneratedSet.TouchesIgnoreInputs(ChangeOf(path, status)));

    [Theory]
    [InlineData(".vscode/settings.json", 'M', true)]
    [InlineData(".vscode/settings.json", 'D', true)]
    [InlineData(".gitignore", 'M', true)]
    [InlineData("src/.gitignore", 'D', true)]
    [InlineData("src/App/App.csproj", 'A', true)]
    [InlineData("web/package.json", 'M', true)]
    [InlineData("sy11a-analyzers.json", 'M', false)]
    [InlineData(".vscode/launch.json", 'M', false)]
    [InlineData("README.md", 'M', false)]
    public void The_SYG0116_trigger_is_the_editor_settings_a_gitignore_or_a_project_file(string path, char status, bool expected)
        => Assert.Equal(expected, GeneratedSet.TouchesEditorInputs(ChangeOf(path, status)));

    [Fact]
    public void A_range_that_touches_nothing_triggers_neither_rule()
    {
        GitChange change = new("feature/x", "origin/master", "base", "head", [], [], PullRequest: null);

        Assert.False(GeneratedSet.TouchesIgnoreInputs(change));
        Assert.False(GeneratedSet.TouchesEditorInputs(change));
    }
}
