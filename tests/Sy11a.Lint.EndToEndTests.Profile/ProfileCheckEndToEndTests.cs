using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// Runs the real <c>sy11a-lint check --changed --workspace</c> against one shared git repository (App -> Lib), reset
/// between tests. The old file App/Legacy.cs has findings at the base (CA1822 on its three methods and more). CA1822 has
/// warn effect in the shipped policy (0006 step 4), so a new one on a changed line is a warning and does not fail the run;
/// the bypass ids (SY-NOWARN, SY-SEVERITY) block. Tests that assert on the same change share its run (<see cref="ScenarioRuns"/>).
/// </summary>
public sealed partial class ProfileCheckEndToEndTests : IClassFixture<ProfileRepoFixture>, IAsyncLifetime
{
    private const string Legacy = "App/Legacy.cs";

    private const string BlockAndWarn = "a NoWarn in App.csproj and a new instance method in the old file";

    private static readonly string[] _extraNames = ["Extra1", "Extra2", "Extra3"];

    private readonly ProfileRepoFixture _repo;

    public ProfileCheckEndToEndTests(ProfileRepoFixture repo)
        => _repo = repo;

    public async ValueTask InitializeAsync() => await _repo.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task EditOfOldMethodWithoutNewFinding_IsCleanAndOldFindingsAreNearbyAsync()
    {
        _repo.EditLine(Legacy, "// the second legacy method", "// the second legacy method, edited");

        ProfileRun run = await _repo.CheckAsync();

        run.AssertClean();
        Assert.Equal(1, run.ChangedFiles);
        Assert.Contains(run.Nearby, f => ProfileRun.RuleOf(f) is "CA1822");
        Assert.All(run.Nearby, f => Assert.Equal(Legacy, ProfileRun.PathOf(f)));
    }

    [Fact]
    public async Task NewLineThatAddsAWarnFinding_WarnsAtThatLineAndTheRunIsCleanAsync()
    {
        int line = AddMethodAtEnd(Legacy, "    internal int Added() => 4;");

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Equal("clean", run.Status);
        Assert.Empty(run.Failing);
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822" && ProfileRun.PathOf(f) is Legacy && ProfileRun.LineOf(f) == line);
        Assert.All(run.Warnings, f => Assert.Equal((Legacy, line), (ProfileRun.PathOf(f), ProfileRun.LineOf(f))));
        Assert.All(run.Warnings, f => Assert.True(ProfileRun.IsWarnEffect(f), f.ToJsonString()));
        Assert.Contains(run.Nearby, f => ProfileRun.RuleOf(f) is "CA1822");
    }

    // 0006 step 4 S2: one block finding (a NoWarn added on a changed line) and one warn finding (CA1822 on a new method)
    // on the change give exit 1, each finding in its own list.
    [Fact]
    public async Task ABlockAndAWarnFindingOnChangedLines_FailWithEachInItsListAsync()
    {
        (int line, ProfileRun run, _) = await _repo.Runs.GetAsync(BlockAndWarn, BlockAndWarnScenario());

        run.AssertExit(1);
        Assert.Equal("findings", run.Status);
        JsonNode failing = Assert.Single(run.Failing);
        Assert.Equal(("SY-NOWARN", "App/App.csproj"), (ProfileRun.RuleOf(failing), ProfileRun.PathOf(failing)));
        Assert.Null(failing["kind"]);
        Assert.Null(failing["effect"]);
        JsonNode warning = Assert.Single(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822");
        Assert.Equal((Legacy, line, "quality", "warn"), (ProfileRun.PathOf(warning), ProfileRun.LineOf(warning), (string?)warning["kind"], (string?)warning["effect"]));
        Assert.DoesNotContain(run.Warnings, f => ProfileRun.RuleOf(f) is "SY-NOWARN");
    }

    [Fact]
    public async Task UntrackedCSharpFileUnderAProject_IsNewSoItsFindingsAreOnTheChangeAsync()
    {
        _repo.Write("App/Fresh.cs", "namespace App;\n\ninternal sealed class Fresh\n{\n    internal int Value() => 1;\n}\n");

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Empty(run.Failing);
        Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822" && ProfileRun.PathOf(f) is "App/Fresh.cs" && ProfileRun.LineOf(f) is 5);
        Assert.All(run.Failing.Concat(run.Warnings), f => Assert.Equal("App/Fresh.cs", ProfileRun.PathOf(f)));
        Assert.Equal(1, run.ChangedFiles);
    }

    [Fact]
    public async Task UntrackedFilesOutsideAnyProjectOrNotCSharp_AreIgnoredAsync()
    {
        _repo.Write("Docs/Stray.cs", "namespace Docs;\n\ninternal sealed class Stray\n{\n    internal int Value() => 1;\n}\n");
        _repo.Write("App/notes.txt", "not code\n");
        _repo.Write("readme.md", "# readme\n");

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Equal("clean", run.Status);
        Assert.Equal(0, run.ChangedFiles);
        Assert.Empty(run.Failing);
        Assert.Empty(run.Nearby);
        Assert.True(run.UnchangedFileFindings > 0, "the old findings are counted, not hidden." + Environment.NewLine + run.Describe());
        Assert.DoesNotContain("Stray", run.Run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnstagedRenameWithOneLineEdit_KeepsOldFindingsNearbyAsync()
    {
        ProfileRun run = await RenameWithOneLineEditRunAsync(
            () =>
            {
                File.Move(_repo.FullPath(Legacy), _repo.FullPath("App/LegacyRenamed.cs"));
                return Task.CompletedTask;
            });

        run.AssertExit(0);
        Assert.Empty(run.Failing);
        Assert.NotEmpty(run.Nearby);
        Assert.All(run.Nearby, f => Assert.Equal("App/LegacyRenamed.cs", ProfileRun.PathOf(f)));
    }

    [Fact]
    public async Task GitMvRenameWithOneLineEdit_KeepsOldFindingsNearbyAsync()
    {
        ProfileRun run = await RenameWithOneLineEditRunAsync(
            async () => _ = await Git.RunAsync(_repo.Root, "mv", Legacy, "App/LegacyRenamed.cs"));

        run.AssertExit(0);
        Assert.Empty(run.Failing);
        Assert.NotEmpty(run.Nearby);
        Assert.All(run.Nearby, f => Assert.Equal("App/LegacyRenamed.cs", ProfileRun.PathOf(f)));
    }

    // Renames the old file with the move, edits one comment line of it, then the run.
    private async Task<ProfileRun> RenameWithOneLineEditRunAsync(Func<Task> move)
    {
        await move();
        _repo.EditLine("App/LegacyRenamed.cs", "// the third legacy method", "// the third legacy method, edited");

        return await _repo.CheckAsync();
    }

    [Fact]
    public async Task CommittedStagedAndUnstagedChanges_AllCountAsync()
    {
        InsertBefore(Legacy, "    internal int First()", "    internal int Extra1() => 1;");
        _ = await Git.RunAsync(_repo.Root, "commit", "-q", "-a", "-m", "committed change");
        InsertBefore(Legacy, "    internal int Second()", "    internal int Extra2() => 2;");
        _ = await Git.RunAsync(_repo.Root, "add", Legacy);
        InsertBefore(Legacy, "    internal int Third()", "    internal int Extra3() => 3;");

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        string[] lines = _repo.ReadLines(Legacy);
        int[] expected = [.. _extraNames.Select(name => Array.FindIndex(lines, l => l.Contains(name, StringComparison.Ordinal)) + 1)];
        Assert.DoesNotContain(0, expected);
        foreach (int line in expected)
        {
            Assert.Contains(run.Warnings, f => ProfileRun.RuleOf(f) is "CA1822" && ProfileRun.PathOf(f) is Legacy && ProfileRun.LineOf(f) == line);
        }

        Assert.Equal(expected.Order(), run.Warnings.Select(f => ProfileRun.LineOf(f)).Distinct().Order());
    }

    [Fact]
    public async Task Run_WritesNothingIntoTheRepositoryButBuildOutputAsync()
    {
        _ = AddMethodAtEnd(Legacy, "    internal int Added() => 4;");
        _repo.Write("App/Fresh.cs", "namespace App;\n\ninternal sealed class Fresh\n{\n    internal int Value() => 1;\n}\n");
        string[] before = await StatusAsync();

        ProfileRun run = await _repo.CheckAsync();

        run.AssertExit(0);
        Assert.Empty(run.Failing);
        string[] added = [.. (await StatusAsync()).Except(before, StringComparer.Ordinal)];
        Assert.All(added, line => Assert.Matches(BuildOutputStatusLine, line));
        Assert.False(Path.GetFullPath(_repo.Workspace).StartsWith(_repo.Root, StringComparison.Ordinal), "the workspace is outside the repository.");
        _ = Assert.Single(Directory.GetFiles(_repo.ReportsDirectory, "*-check.json"));
        _ = Assert.Single(Directory.GetFiles(_repo.ReportsDirectory, "*-check.md"));
    }

    [Fact]
    public async Task Markdown_HasStatusLineFailingWarningsAndNearbySectionsThenTheReportPathAsync()
    {
        (_, ProfileRun run, string? markdown) = await _repo.Runs.GetAsync(BlockAndWarn, BlockAndWarnScenario());

        run.AssertExit(1);
        string[] lines = run.Run.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Matches(StatusLine, lines[0]);
        int failing = Array.IndexOf(lines, "## Failing");
        int warnings = Array.IndexOf(lines, "## Warnings on changed lines");
        int nearby = Array.IndexOf(lines, "## Nearby");
        Assert.True(failing > 0, run.Describe());
        Assert.True(warnings > failing, run.Describe());
        Assert.True(nearby > warnings, run.Describe());
        Assert.Contains(lines[(failing + 1)..warnings], l => l.StartsWith("- App/App.csproj:", StringComparison.Ordinal) && l.Contains(" SY-NOWARN ", StringComparison.Ordinal));
        Assert.Contains(lines[(warnings + 1)..nearby], l => l.StartsWith("- App/Legacy.cs:", StringComparison.Ordinal) && l.Contains(" CA1822 ", StringComparison.Ordinal));
        Assert.Equal("report: " + run.JsonPath, lines[^1]);

        Assert.True(markdown is not null, "the run wrote no Markdown report next to " + run.JsonPath);
        Assert.StartsWith(markdown.Replace("\r\n", "\n", StringComparison.Ordinal), run.Run.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    // The shared scenario (#864) of the block-and-warn tests: a NoWarn added to App.csproj (a block finding) and a new instance
    // method at the end of the old file (a warn finding), one run. Captured with it: the method's line and the Markdown report the
    // run wrote next to its JSON report (the next test's reset deletes the reports).
    private Func<Task<BlockAndWarnOutcome>> BlockAndWarnScenario()
    {
        return async () =>
        {
            string project = _repo.Read("App/App.csproj");
            _repo.Write("App/App.csproj", project.Replace("</PropertyGroup>", "  <NoWarn>$(NoWarn);CA1031</NoWarn>\n  </PropertyGroup>", StringComparison.Ordinal));
            int line = AddMethodAtEnd(Legacy, "    internal int Added() => 4;");

            ProfileRun run = await _repo.CheckAsync();

            string markdownPath = Path.ChangeExtension(run.JsonPath, ".md");
            string? markdown = File.Exists(markdownPath) ? await File.ReadAllTextAsync(markdownPath, TestContext.Current.CancellationToken) : null;
            return new BlockAndWarnOutcome(line, run, markdown);
        };
    }

    private sealed record BlockAndWarnOutcome(int Line, ProfileRun Run, string? Markdown);

    // Inserts the method and a blank line above the first line that starts with the anchor.
    private void InsertBefore(string relativePath, string anchor, string method)
    {
        List<string> lines = [.. _repo.ReadLines(relativePath)];
        int index = lines.FindIndex(l => l.StartsWith(anchor, StringComparison.Ordinal));
        Assert.True(index >= 0, $"'{anchor}' is not in {relativePath}.");
        lines.InsertRange(index, [method, string.Empty]);
        _repo.WriteLines(relativePath, lines);
    }

    // Adds the method before the class's closing brace and returns its 1-based line.
    private int AddMethodAtEnd(string relativePath, string method)
    {
        List<string> lines = [.. _repo.ReadLines(relativePath)];
        int closing = lines.FindLastIndex(l => l is "}");
        lines.InsertRange(closing, [string.Empty, method]);
        _repo.WriteLines(relativePath, lines);
        return closing + 2;
    }

    private async Task<string[]> StatusAsync()
    {
        string output = await Git.RunAsync(_repo.Root, "status", "--porcelain", "--ignored");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    // `!! App/bin/`, `!! Lib/obj/`: the build's own, ignored output.
    [GeneratedRegex(@"^!! (.+/)?(bin|obj)/$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BuildOutputStatusLine { get; }

    [GeneratedRegex(@"^sy11a-lint: findings vs base \([0-9a-f]{7}\): \d+ failing, \d+ nearby, \d+ unchanged-file findings?, \d+ warnings?$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex StatusLine { get; }
}
