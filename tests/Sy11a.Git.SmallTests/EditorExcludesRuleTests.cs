using Sy11a.Gate;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GeneratedOutputRuleSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0116, editor shows generated output (0010 R-070, C-13): a warning per set directory <c>.vscode/settings.json</c> leaves
/// visible, <c>search.exclude</c> inheriting <c>files.exclude</c>, the <c>editor-settings-absent</c> note, JSON with comments,
/// and the <c>SYG-EDITOR</c> problem. The catalog entry, the trigger, the finding shape and the git failures are in
/// <see cref="GeneratedOutputRulesTests"/>.
/// </summary>
public sealed class EditorExcludesRuleTests
{
    private const string Settings = ".vscode/settings.json";

    private const string Project = "src/App/App.csproj";

    private const string HidesBoth = "{ \"files.exclude\": { \"**/bin\": true, \"**/obj\": true } }";

    // The settings texts that do not read as one JSON object: broken, empty, not an object, over 1 MiB, nested too deep.
    public static TheoryData<string> Unreadable { get; } =
    [
        "{ \"files.exclude\": { \"**/bin\": true ",
        "not json",
        string.Empty,
        "[]",
        "[{ \"files.exclude\": { \"**/bin\": true } }]",
        "\"files.exclude\"",
        "{ \"files.exclude\": { \"**/bin\": true } } { }",
        HidesBoth + new string(' ', 1_048_577 - HidesBoth.Length),
        "{ \"files.exclude\": " + string.Concat(Enumerable.Repeat("{ \"a\": ", 80)) + "true" + new string('}', 80) + " }",
    ];

    private static FakeGitReader HeadWith(string settingsText, string tracked = Project)
        => Head(tracked, Settings + "=" + settingsText);

    [Theory]
    [InlineData("{}", Project, "src/App/bin/,src/App/obj/")]
    [InlineData(HidesBoth, Project, "")]
    [InlineData("{ \"files.exclude\": { \"**/bin/**\": true, \"**/obj/**\": true } }", Project, "")]
    [InlineData("{ \"files.exclude\": { \"**/{bin,obj}\": true } }", Project, "")]
    [InlineData("{ \"files.exclude\": { \"**/{bin,{obj,out}}\": true } }", Project, "")]
    [InlineData("{ \"files.exclude\": { \"src/App/bin\": true, \"src/App/obj\": true } }", Project, "")]
    [InlineData("{ \"files.exclude\": { \"src\": true } }", Project, "")]
    [InlineData("{ \"files.exclude\": { \"src/**\": true } }", Project, "")]
    [InlineData("{ \"files.exclude\": { \"./**/bin\": true, \"./**/obj\": true } }", Project, "")]
    [InlineData("{ \"files.exclude\": { \"**/bin\": true, \"**/obj\": true }, \"search.exclude\": { \"**/bin\": true, \"**/obj\": true } }", Project, "")]
    [InlineData("{ \"files.exclude\": { \"bin\": true, \"obj\": true } }", Project, "src/App/bin/,src/App/obj/")]
    [InlineData("{ \"files.exclude\": { \"bin\": true, \"obj\": true } }", "App.csproj", "")]
    [InlineData("{ \"files.exclude\": { \"**/bin\": true }, \"search.exclude\": { \"**/obj\": true } }", Project, "src/App/obj/")]
    [InlineData("{ \"search.exclude\": { \"**/bin\": true, \"**/obj\": true } }", Project, "src/App/bin/,src/App/obj/")]
    [InlineData("{ \"files.exclude\": { \"**/bin\": false, \"**/obj\": true } }", Project, "src/App/bin/")]
    [InlineData("{ \"files.exclude\": { \"**/bin\": { \"when\": \"$(basename).ts\" }, \"**/obj\": true } }", Project, "src/App/bin/")]
    [InlineData("{ \"files.exclude\": { \"**/bin\": \"true\", \"**/obj\": true } }", Project, "src/App/bin/")]
    [InlineData("{ \"files.exclude\": { \"**/bin\": 1, \"**/obj\": true } }", Project, "src/App/bin/")]
    [InlineData("{ \"files.exclude\": 5 }", Project, "src/App/bin/,src/App/obj/")]
    [InlineData("{ \"files.exclude\": [\"**/bin\"] }", Project, "src/App/bin/,src/App/obj/")]
    [InlineData("{ \"files.exclude\": null }", Project, "src/App/bin/,src/App/obj/")]
    [InlineData("{ \"files\": { \"exclude\": { \"**/bin\": true, \"**/obj\": true } } }", Project, "src/App/bin/,src/App/obj/")]
    [InlineData("// editor settings\n{\n  /* generated output */\n  \"files.exclude\": {\n    \"**/bin\": true, // build\n    \"**/obj\": true,\n  },\n}\n", Project, "")]
    [InlineData(HidesBoth, Project + ",web/package.json", "web/node_modules/")]
    public async Task Each_set_directory_files_exclude_leaves_visible_is_one_warningAsync(string settingsText, string tracked, string subjects)
    {
        RuleOutcome outcome = await RunAsync("SYG0116", HeadWith(settingsText, tracked), Settings);

        Assert.Equal(subjects, Subjects(outcome.Findings));
        Assert.Null(outcome.Problem);
        Assert.Empty(outcome.Advisory);
    }

    [Theory]
    [InlineData("{}", "src/App/bin/", "files.exclude|search.exclude|\"**/bin\": true", "")]
    [InlineData("{ \"search.exclude\": { \"**/bin\": true, \"**/obj\": true } }", "src/App/bin/", "files.exclude|\"**/bin\": true", "search.exclude")]
    [InlineData("{ \"files.exclude\": { \"**/bin\": true }, \"search.exclude\": { \"**/obj\": true } }", "src/App/obj/", "files.exclude|\"**/obj\": true", "search.exclude")]
    public async Task The_warning_names_the_key_that_leaves_the_directory_visible_and_the_glob_to_mapAsync(string settingsText, string subject, string named, string absent)
    {
        string message = FindingOf(await FindingsAsync("SYG0116", HeadWith(settingsText), Settings), subject).Message;

        Assert.StartsWith(subject + " is generated output that .vscode/settings.json leaves visible in ", message, StringComparison.Ordinal);
        Assert.All(Split(named, '|'), part => Assert.Contains(part, message, StringComparison.Ordinal));
        Assert.All(Split(absent, '|'), part => Assert.DoesNotContain(part, message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_settings_file_of_one_mebibyte_is_readAsync()
        => Assert.Empty(await FindingsAsync("SYG0116", HeadWith(HidesBoth + new string(' ', 1_048_576 - HidesBoth.Length)), Settings));

    [Theory]
    [MemberData(nameof(Unreadable))]
    public async Task A_settings_file_that_does_not_read_as_an_object_is_SYG_EDITORAsync(string settingsText)
    {
        ToolProblem problem = await ProblemAsync("SYG0116", HeadWith(settingsText), Settings);

        Assert.Equal("SYG-EDITOR", problem.Id);
        Assert.StartsWith("SYG0116 could not read .vscode/settings.json: ", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Project, Project, true)]
    [InlineData("README.md", ".gitignore", false)]
    public async Task Without_the_settings_file_the_note_stands_alone_when_a_set_directory_existsAsync(string tracked, string changed, bool note)
    {
        FakeGitReader git = Head(tracked, string.Empty);

        RuleOutcome outcome = await RunAsync("SYG0116", git, changed);

        Assert.Equal((0, null), (outcome.Findings.Count, outcome.Problem));
        string[] kinds = note ? ["editor-settings-absent"] : [];
        Assert.Equal(kinds, outcome.Advisory.Select(static signal => signal.Kind), StringComparer.Ordinal);
        Assert.All(outcome.Advisory, static signal => Assert.Equal((null, "no .vscode/settings.json at the head: the editor shows generated output"), (signal.Path, signal.Message)));
    }
}
