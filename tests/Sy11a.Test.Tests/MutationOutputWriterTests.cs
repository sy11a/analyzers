using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.FileTree;
using Sy11a.Test.Cli;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

[Collection("Console")]
public sealed class MutationOutputWriterTests
{
    private static readonly ChangeSet _changeSet = new("origin/master", MutationFixtures.Base, ["src/A.cs"]);

    private static async Task<(int ExitCode, string Stdout, string Stderr)> WriteAsync(string? output, string root, ChangeSet? changeSet = null)
    {
        using ConsoleCapture console = new();
        int exit = await MutationOutputWriter.WriteAllOutputAsync(
            output,
            MutationFixtures.Head,
            changeSet?.BaseSha,
            changeSet?.BaseRef,
            [],
            new SurvivorCounts(SurvivedMutants: 0, SurvivedLines: 0, DroppedByCap: 0, NoFastTest: 0),
            [],
            [],
            [],
            ["large"],
            root,
            TestContext.Current.CancellationToken);
        return (exit, console.Stdout, console.Stderr);
    }

    // The Stryker path with no runs: the selection step has no project to index, so the notes are the extra notes.
    private static async Task<(int ExitCode, string Stdout, string Stderr)> WriteStrykerAsync(string output, string root, IReadOnlyList<string>? extraNotes)
    {
        using ConsoleCapture console = new();
        int exit = await MutationOutputWriter.WriteStrykerOutputAsync(
            output,
            [],
            [],
            new Dictionary<string, string>(StringComparer.Ordinal),
            [],
            changedLines: null,
            [],
            MutationFixtures.Head,
            [],
            baseSha: null,
            baseRef: null,
            root,
            extraNotes,
            TestContext.Current.CancellationToken);
        return (exit, console.Stdout, console.Stderr);
    }

    // The console of the test process redirected to two writers while it lives (the class sits in the "Console"
    // collection, so no other test writes to the console meanwhile); disposing it puts the original writers back.
    private sealed class ConsoleCapture : IDisposable
    {
        private readonly StringWriter _stdout = new();
        private readonly StringWriter _stderr = new();
        private readonly Action _restore;

        public ConsoleCapture()
        {
            TextWriter originalOut = Console.Out;
            TextWriter originalError = Console.Error;
            _restore = () =>
            {
                Console.SetOut(originalOut);
                Console.SetError(originalError);
            };
            Console.SetOut(_stdout);
            Console.SetError(_stderr);
        }

        public string Stdout => _stdout.ToString();

        public string Stderr => _stderr.ToString();

        public void Dispose()
        {
            _restore();
            _stdout.Dispose();
            _stderr.Dispose();
        }
    }

    [Fact]
    public async Task Writes_the_json_to_a_relative_output_under_the_repository_rootAsync()
    {
        using TempDirectory temp = new();

        (int exit, _, _) = await WriteAsync("artifacts/out/mutate.json", temp.Path);

        Assert.Equal(0, exit);
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(temp.Combine("artifacts", "out", "mutate.json"), TestContext.Current.CancellationToken));
        Assert.Equal(MutationFixtures.Head, document.RootElement.GetProperty("head").GetString());
        Assert.Equal(0, document.RootElement.GetProperty("survivors").GetArrayLength());
        Assert.Equal("large", document.RootElement.GetProperty("skippedLarge")[0].GetString());
    }

    [Fact]
    public async Task Writes_the_json_to_an_absolute_outputAsync()
    {
        using TempDirectory temp = new();
        string output = temp.Combine("abs.json");

        (int exit, _, _) = await WriteAsync(output, temp.Path);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(output));
    }

    [Fact]
    public async Task Without_output_the_json_goes_to_the_default_file_under_the_repository_rootAsync()
    {
        using TempDirectory temp = new();

        (int exit, _, _) = await WriteAsync(output: null, temp.Path);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(temp.Combine("artifacts", "sy11a-test", "mutate.json")));
    }

    [Fact]
    public async Task The_change_set_supplies_base_and_base_refAsync()
    {
        using TempDirectory temp = new();

        _ = await WriteAsync("out.json", temp.Path, _changeSet);

        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(temp.Combine("out.json"), TestContext.Current.CancellationToken));
        Assert.Equal(MutationFixtures.Base, document.RootElement.GetProperty("base").GetString());
        Assert.Equal("origin/master", document.RootElement.GetProperty("baseRef").GetString());
    }

    [Fact]
    public async Task Without_a_change_set_base_and_base_ref_are_nullAsync()
    {
        using TempDirectory temp = new();

        _ = await WriteAsync("out.json", temp.Path);

        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(temp.Combine("out.json"), TestContext.Current.CancellationToken));
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("base").ValueKind);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("baseRef").ValueKind);
    }

    [Fact]
    public async Task Stdout_carries_the_markdown_and_then_the_json_path_lineAsync()
    {
        using TempDirectory temp = new();
        string output = temp.Combine("out.json");

        (_, string stdout, _) = await WriteAsync(output, temp.Path, _changeSet);

        Assert.StartsWith("## Mutation testing (report only)", stdout, StringComparison.Ordinal);
        Assert.Contains("No survivors.", stdout, StringComparison.Ordinal);
        Assert.EndsWith($"json: {output}{Environment.NewLine}", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stdout_json_line_is_the_default_full_path_when_no_output_is_givenAsync()
    {
        using TempDirectory temp = new();

        (_, string stdout, _) = await WriteAsync(output: null, temp.Path);

        Assert.EndsWith($"json: {temp.Combine("artifacts", "sy11a-test", "mutate.json")}{Environment.NewLine}", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stderr_carries_the_counts_summary_and_not_the_json_pathAsync()
    {
        using TempDirectory temp = new();

        (_, _, string stderr) = await WriteAsync("out.json", temp.Path);

        Assert.Contains("survivors: 0, survivedMutants: 0", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("mutate:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Output_under_a_regular_file_is_a_workspace_refusal_with_exit_2Async()
    {
        using TempDirectory temp = new();
        _ = temp.WriteFile("blocker", "a file, not a directory");

        (int exit, string stdout, string stderr) = await WriteAsync("blocker/out.json", temp.Path);

        Assert.Equal(2, exit);
        Assert.StartsWith("sy11a-test: SY-WORKSPACE: ", stderr, StringComparison.Ordinal);
        Assert.StartsWith("json: none (" + TreeWriteMessages.DirectoryReason, ReportRefusal.LastLine(stdout), StringComparison.Ordinal);
        Assert.StartsWith("## Mutation testing (report only)", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Output_that_is_a_directory_is_a_workspace_refusal_with_exit_2Async()
    {
        using TempDirectory temp = new();
        _ = Directory.CreateDirectory(temp.Combine("taken.json"));

        (int exit, string stdout, string stderr) = await WriteAsync("taken.json", temp.Path);

        Assert.Equal(2, exit);
        Assert.StartsWith("sy11a-test: SY-WORKSPACE: ", stderr, StringComparison.Ordinal);
        Assert.StartsWith("json: none (", ReportRefusal.LastLine(stdout), StringComparison.Ordinal);
        Assert.StartsWith("## Mutation testing (report only)", stdout, StringComparison.Ordinal);
    }

    // #246: the interrupted note reaches the JSON and the Markdown through `extraNotes`.
    [Fact]
    public async Task Extra_notes_are_written_to_the_json_notes_and_the_markdownAsync()
    {
        using TempDirectory temp = new();
        const string note = "interrupted: stopped by a signal after 1 of 2 pairs";

        (int exit, string stdout, _) = await WriteStrykerAsync("out.json", temp.Path, [note]);

        Assert.Equal(0, exit);
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(temp.Combine("out.json"), TestContext.Current.CancellationToken));
        Assert.Equal([note], document.RootElement.GetProperty("notes").EnumerateArray().Select(static e => e.GetString()), StringComparer.Ordinal);
        Assert.Contains(note, stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_extra_notes_the_stryker_path_writes_no_notesAsync()
    {
        using TempDirectory temp = new();

        (int exit, _, _) = await WriteStrykerAsync("out.json", temp.Path, extraNotes: null);

        Assert.Equal(0, exit);
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(temp.Combine("out.json"), TestContext.Current.CancellationToken));
        Assert.Equal(0, document.RootElement.GetProperty("notes").GetArrayLength());
    }

    // #246: the JSON is written to `<output>.<guid>.tmp` and moved into place.
    [Fact]
    public async Task A_successful_write_leaves_a_parsable_json_and_no_tmp_fileAsync()
    {
        using TempDirectory temp = new();
        string output = temp.Combine("out.json");
        _ = temp.WriteFile("out.json", "stale, not json");

        (int exit, _, _) = await WriteStrykerAsync(output, temp.Path, extraNotes: null);

        Assert.Equal(0, exit);
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
        Assert.Equal(MutationFixtures.Head, document.RootElement.GetProperty("head").GetString());
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
        Assert.Equal([output], Directory.GetFiles(temp.Path), StringComparer.Ordinal);
    }

    [Fact]
    public async Task Output_that_is_a_directory_leaves_no_tmp_fileAsync()
    {
        using TempDirectory temp = new();
        _ = Directory.CreateDirectory(temp.Combine("taken.json"));

        (int exit, _, _) = await WriteAsync("taken.json", temp.Path);

        Assert.Equal(2, exit);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
    }

    [Fact]
    public async Task A_fresh_clone_gets_the_default_directories_made_by_the_writeAsync()
    {
        using TempDirectory temp = new();
        string expected = temp.Combine("artifacts", "sy11a-test", "mutate.json");
        Assert.False(Directory.Exists(temp.Combine("artifacts")));

        (int exit, string stdout, _) = await WriteAsync(output: null, temp.Path);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(expected));
        Assert.Equal("json: " + expected, ReportRefusal.LastLine(stdout));
    }

    [Fact]
    public async Task A_link_at_artifacts_inside_the_tree_is_refused_and_nothing_goes_through_itAsync()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts -> {O}");

        (int exit, string stdout, string stderr) = await WriteAsync(output: null, lab.Resolve("{R}"));

        ReportRefusal.AssertLinkRefused(lab, "sy11a-test", exit, stdout, stderr, label: "json");
        Assert.StartsWith("## Mutation testing (report only)", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_link_at_the_tool_directory_inside_the_tree_is_refusedAsync()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/artifacts/sy11a-test -> {O}");

        (int exit, string stdout, string stderr) = await WriteAsync(output: null, lab.Resolve("{R}"));

        ReportRefusal.AssertLinkRefused(lab, "sy11a-test", exit, stdout, stderr, label: "json");
    }

    [Fact]
    public async Task An_explicit_relative_output_through_a_link_inside_the_tree_is_refusedAsync()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/reports -> {O}");

        (int exit, string stdout, string stderr) = await WriteAsync("reports/m.json", lab.Resolve("{R}"));

        ReportRefusal.AssertLinkRefused(lab, "sy11a-test", exit, stdout, stderr, label: "json");
    }

    [Fact]
    public async Task The_stryker_path_refuses_a_link_the_same_wayAsync()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/reports -> {O}");

        (int exit, string stdout, string stderr) = await WriteStrykerAsync("reports/m.json", lab.Resolve("{R}"), extraNotes: null);

        ReportRefusal.AssertLinkRefused(lab, "sy11a-test", exit, stdout, stderr, label: "json");
    }

    [Fact]
    public async Task An_explicit_absolute_output_wholly_outside_the_tree_is_writtenAsync()
    {
        using TempDirectory root = new();
        using TempDirectory outside = new();
        string output = outside.Combine("out", "m.json");

        (int exit, string stdout, _) = await WriteAsync(output, root.Path);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(output));
        Assert.Equal("json: " + output, ReportRefusal.LastLine(stdout));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root.Path));
    }

    // M2 (#794): a refused write still prints the survivor report, then the none line last; the exit code is 2 and the problem is on stderr.
    [Fact]
    public async Task A_refused_write_prints_the_survivor_markdown_before_the_json_none_lineAsync()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/reports -> {O}");

        (int exit, string stdout, string stderr) = await WriteAsync("reports/m.json", lab.Resolve("{R}"), _changeSet);

        ReportRefusal.AssertLinkRefused(lab, "sy11a-test", exit, stdout, stderr, label: "json");
        string[] lines = [.. stdout.TrimEnd().Split('\n').Select(line => line.TrimEnd('\r'))];
        Assert.StartsWith("## Mutation testing (report only)", lines[0], StringComparison.Ordinal);
        Assert.Contains("No survivors.", stdout, StringComparison.Ordinal);
        Assert.StartsWith("json: none (", lines[^1], StringComparison.Ordinal);
        Assert.Equal(1, lines.Count(line => line.StartsWith("json:", StringComparison.Ordinal)));
        Assert.True(stdout.IndexOf("No survivors.", StringComparison.Ordinal) < stdout.LastIndexOf("json: none (", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_refusal_problem_on_stderr_carries_the_shared_workspace_idAsync()
    {
        using LinkLab lab = LinkLab.With("dir-link {R}/reports -> {O}");

        (_, _, string stderr) = await WriteAsync("reports/m.json", lab.Resolve("{R}"));

        Assert.StartsWith("sy11a-test: " + SarifReportFile.WorkspaceProblemId + ": ", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rooted_output_with_dot_segments_is_printed_normalisedAsync()
    {
        using TempDirectory temp = new();
        string spelled = temp.Combine("a", "..", "n", "m.json");
        string normalised = temp.Combine("n", "m.json");

        (int exit, string stdout, _) = await WriteAsync(spelled, temp.Path);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(normalised));
        Assert.Equal("json: " + normalised, ReportRefusal.LastLine(stdout));
    }
}
