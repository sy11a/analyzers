using System.Globalization;
using System.Text.Json;

namespace Sy11a.Git.Tests;

/// <summary>
/// SYG0114 to SYG0116 as a process (0010 R-068 to R-070, S-6, C-13): a real repository where a new project without an
/// ignore line is exit 1 whatever the machine's own excludes or the working tree say, a tracked build output fires on a
/// range that does not touch it, editor warnings alone are exit 0, and an unreadable editor file or a bad
/// <c>generatedDirs</c> entry is exit 2. A git that cannot answer the rule is pinned by the small rule tests: an object
/// removed from a real repository fails the settings read before any rule runs.
/// </summary>
public sealed class GeneratedOutputCliTests
{
    private const string Csproj = "src/App/App.csproj=<Project Sdk=\"Microsoft.NET.Sdk\" />\n";

    private const string S6 = ".gitignore=*.log\n|" + Csproj;

    private const string Covered = ".gitignore=bin/\nobj/\n|" + Csproj;

    private const string S6Findings = "SYG0114 error src/App/bin/;SYG0114 error src/App/obj/";

    private const string EditorWarnings = "SYG0116 warning src/App/bin/;SYG0116 warning src/App/obj/";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The commits are "path=text" pairs separated by '|', one commit each. The setup is what happens around them:
    // "branch" commits them on feature/x; "base" commits them on master, pushes it and changes only README.md on feature/x;
    // "global-ignore", "info-exclude" and "worktree" add an ignore of bin/ and obj/ the head does not hold.
    [Theory]
    [InlineData("branch", S6, "exit 1||" + S6Findings, "printf '%s\\n' 'bin/' >> '.gitignore' && git add -- '.gitignore' && git commit -m 'chore: ignore bin/' -- '.gitignore'", "editor-settings-absent")]
    [InlineData("global-ignore", S6, "exit 1||" + S6Findings, "", "")]
    [InlineData("info-exclude", S6, "exit 1||" + S6Findings, "", "")]
    [InlineData("worktree", S6, "exit 1||" + S6Findings, "", "")]
    [InlineData("branch", Covered, "exit 0||", "", "editor-settings-absent")]
    [InlineData("base", "src/App/bin/App.dll=binary\n", "exit 1||SYG0115 error src/App/bin/", "git rm -r --cached -- 'src/App/bin' && git commit -m 'chore: untrack src/App/bin'", "")]
    [InlineData("branch", Covered + "|.vscode/settings.json={\n  // hides nothing yet\n  \"editor.tabSize\": 4,\n}\n", "exit 0||" + EditorWarnings, "", "")]
    [InlineData("branch", S6 + "|.vscode/settings.json={}\n", "exit 1||" + S6Findings + ";" + EditorWarnings, "", "")]
    [InlineData("branch", Covered + "|.vscode/settings.json={\n  /* generated */\n  \"files.exclude\": { \"**/bin\": true, \"**/obj\": true, },\n}\n", "exit 0||", "", "")]
    [InlineData("branch", Covered + "|.vscode/settings.json={ \"files.exclude\": \n", "exit 2|SYG-EDITOR|", "", "")]
    [InlineData("branch", ".gitignore=bin/\nobj/\n|web/dist/app.js=app\n|sy11a-analyzers.json={ \"schemaVersion\": 1, \"git\": { \"generatedDirs\": [\"dist\"] } }\n", "exit 1||SYG0114 error web/dist/;SYG0115 error web/dist/", "", "")]
    [InlineData("branch", "sy11a-analyzers.json={ \"schemaVersion\": 1, \"git\": { \"generatedDirs\": [\"web/dist\"] } }\n", "exit 2|SY-SETTINGS|", "", "")]
    public async Task The_check_of_a_real_repository_ends_with_its_exit_problems_and_findingsAsync(string setup, string commits, string expected, string fix, string advisory)
    {
        using GitFixture fixture = await ArrangeAsync(setup, commits);

        GitRun run = await GitTool.RunAsync(fixture.WorkDirectory, EnvironmentOf(setup, fixture), Token, "check");

        SarifFile sarif = SarifFile.Read(fixture.DefaultSarif);
        string summary = Summary(run, sarif);
        Assert.True(string.Equals(expected, summary, StringComparison.Ordinal), summary + Environment.NewLine + run.Describe());
        Assert.True(fix.Length is 0 || FixesOf(sarif).Contains(fix, StringComparer.Ordinal), fix + " is not among " + string.Join(" / ", FixesOf(sarif)));
        Assert.True(advisory.Length is 0 || sarif.AdvisoryRows.Any(row => string.Equals(row.Kind, advisory, StringComparison.Ordinal)), advisory + " is not among the notes");
    }

    private static async Task<GitFixture> ArrangeAsync(string setup, string commits)
    {
        bool onBase = setup is "base";
        GitFixture fixture = onBase
            ? await GitFixture.CreateAsync("master", withOrigin: true, Token)
            : await GitFixture.FeatureBranchAsync(Token);
        foreach (string commit in commits.Split('|'))
        {
            int equals = commit.IndexOf('=', StringComparison.Ordinal);
            _ = await fixture.CommitFileAsync(commit[..equals], commit[(equals + 1)..], "chore: add " + commit[..equals], Token);
        }

        if (onBase)
        {
            _ = await fixture.GitAsync(Token, "push", "--quiet", "origin", "master");
            _ = await fixture.GitAsync(Token, "switch", "--quiet", "-c", "feature/x");
            _ = await fixture.CommitFileAsync("README.md", "root and more\n", "docs: readme", Token);
        }

        // An ignore the head does not hold: git itself now ignores the directory, the gate must not.
        string? ignoreFile = setup switch
        {
            "global-ignore" => Path.Combine(fixture.SideDirectory, "xdg", "git", "ignore"),
            "info-exclude" => Path.Combine(fixture.WorkDirectory, ".git", "info", "exclude"),
            "worktree" => Path.Combine(fixture.WorkDirectory, ".gitignore"),
            _ => null,
        };
        if (ignoreFile is not null)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(ignoreFile)!);
            await File.WriteAllTextAsync(ignoreFile, "*.log\nbin/\nobj/\n", Token);
        }

        return fixture;
    }

    // The machine of the global-ignore setup: a HOME whose git ignore file holds bin/ and obj/.
    private static Dictionary<string, string>? EnvironmentOf(string setup, GitFixture fixture)
    {
        return setup is "global-ignore"
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["HOME"] = fixture.SideDirectory,
                ["XDG_CONFIG_HOME"] = Path.Combine(fixture.SideDirectory, "xdg"),
            }
            : null;
    }

    // The run in one line: "exit N|problem ids|rule level subject" of every result, the results in ordinal order.
    private static string Summary(GitRun run, SarifFile sarif)
    {
        using JsonDocument document = JsonDocument.Parse(sarif.Text);
        IEnumerable<string> results = document.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray()
            .Select(static result => result.GetProperty("ruleId").GetString() + " " + result.GetProperty("level").GetString() + " " + result.GetProperty("properties").GetProperty("sy11a.subject").GetString())
            .Order(StringComparer.Ordinal);
        return string.Create(CultureInfo.InvariantCulture, $"exit {run.ExitCode}|{string.Join(',', sarif.ProblemIds)}|{string.Join(';', results)}");
    }

    // The fix command of every result that has one.
    private static List<string> FixesOf(SarifFile sarif)
    {
        using JsonDocument document = JsonDocument.Parse(sarif.Text);
        List<string> fixes = [];
        foreach (JsonElement result in document.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray())
        {
            if (result.GetProperty("properties").TryGetProperty("sy11a.fix.command", out JsonElement fix))
            {
                fixes.Add(fix.GetString()!);
            }
        }

        return fixes;
    }
}
