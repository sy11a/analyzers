using System.Text.Json;
using Sy11a.Lint.Tests;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// `sy11a-test mutate --full` as a real process on small throw-away repositories (0002 R-093). The projects have no
/// package references, so the real `dotnet restore` and graph read run without a package source.
/// </summary>
public sealed class MutateFullEndToEndTests : IDisposable
{
    private const string LibProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
          </PropertyGroup>
        </Project>
        """;

    private const string LargeTestProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <IsTestProject>true</IsTestProject>
            <Sy11aTestTier>large</Sy11aTestTier>
          </PropertyGroup>
          <ItemGroup>
            <ProjectReference Include="../Lib/Lib.csproj" />
          </ItemGroup>
        </Project>
        """;

    private const string Solution = """
        <Solution>
          <Project Path="src/Lib/Lib.csproj" />
          <Project Path="src/Lib.LargeTests/Lib.LargeTests.csproj" />
        </Solution>
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sy11a-test-e2e-mutate-" + Guid.NewGuid().ToString("N"));

    private string? _toolCopy;

    public void Dispose()
    {
        Delete(_root);
        Delete(_toolCopy);
    }

    private static void Delete(string? directory)
    {
        if (directory is null)
        {
            return;
        }

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string Write(string relativePath, string content)
    {
        string path = Path.Combine(_root, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    // `sy11a-test mutate --full` on the target, the JSON written to the output, with no variables over the inherited ones.
    private GateRun MutateFull(string target, string output)
        => new(_root, ["mutate", "--full", target, "--output", output], new Dictionary<string, string>(StringComparer.Ordinal), output);

    // The only test project is large tier: nothing is kept, so Stryker is neither installed nor started (no Docker, no
    // download) and the report lists the project as skipped.
    [Fact]
    public async Task Full_run_whose_only_test_project_is_large_exits_zero_and_lists_it_as_skippedAsync()
    {
        _ = Write("src/Lib/Lib.csproj", LibProject);
        _ = Write("src/Lib.LargeTests/Lib.LargeTests.csproj", LargeTestProject);
        string solution = Write("Lib.slnx", Solution);
        string output = Path.Combine(_root, "out", "f.json");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(output)!);

        // `--full` records the repository HEAD, so the throw-away repository needs a commit.
        await Git.InitAsync(_root);
        _ = await Git.RunAsync(_root, "add", "-A");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "initial");
        string headSha = await Git.RunAsync(_root, "rev-parse", "HEAD");

        CheckRun run = await ToolHarness.RunAsync(MutateFull(solution, output));

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.DoesNotContain("could not install Stryker", run.Error, StringComparison.Ordinal);
        Assert.EndsWith("json: " + output, run.Output.TrimEnd(), StringComparison.Ordinal);
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
        JsonElement root = document.RootElement;
        Assert.Equal(headSha.Trim(), root.GetProperty("head").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("base").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("baseRef").ValueKind);
        Assert.Equal(["Lib.LargeTests"], root.GetProperty("skippedLarge").EnumerateArray().Select(e => e.GetString()), StringComparer.Ordinal);
        Assert.Empty(root.GetProperty("runs").EnumerateArray());
        Assert.Empty(root.GetProperty("survivors").EnumerateArray());
    }

    // The tool copied without its sy11a-test.targets, on a project whose restore would fail: the run stops at the targets
    // check, before any restore, so the message is the targets one and not SY-BUILD.
    [Fact]
    public async Task Full_run_without_the_targets_file_fails_before_any_restoreAsync()
    {
        string project = Write("src/Lib/Lib.csproj", "this is not xml");

        // The copy of the tool sits next to the test assembly (on disk), not under the temp path, which can be RAM.
        string toolDirectory = Path.Combine(AppContext.BaseDirectory, "tool-without-targets-" + Guid.NewGuid().ToString("N"));
        _toolCopy = toolDirectory;
        _ = Directory.CreateDirectory(toolDirectory);
        foreach (string file in Directory.GetFiles(ToolLocation.Directory))
        {
            if (!string.Equals(Path.GetFileName(file), "sy11a-test.targets", StringComparison.Ordinal))
            {
                File.Copy(file, Path.Combine(toolDirectory, Path.GetFileName(file)));
            }
        }

        (_, int exitCode, _, string error) = await ChildProcess.RunToolAsync(
            _root,
            Path.Combine(toolDirectory, "Sy11a.Test.dll"),
            ["mutate", "--full", project],
            environment: null,
            TierTimeout.CommandBound,
            TestContext.Current.CancellationToken);

        Assert.True(exitCode is 2, error);
        Assert.Contains("sy11a-test: targets file not found next to assembly", error, StringComparison.Ordinal);
        Assert.DoesNotContain("SY-BUILD", error, StringComparison.Ordinal);
    }

    // A project file that is not valid XML: the real restore fails, and the run ends with the restore's exit code and
    // output tail, before the graph is read.
    [Fact]
    public async Task Full_run_with_a_failing_restore_exits_two_with_sy_buildAsync()
    {
        string project = Write("src/Lib/Lib.csproj", "this is not xml");

        CheckRun run = await ToolHarness.RunAsync(MutateFull(project, Path.Combine(_root, "out", "f.json")));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-test: SY-BUILD: the restore failed (exit ", run.Error, StringComparison.Ordinal);
        Assert.Contains("Output tail:", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "out", "f.json")));
    }

    // The target-shape errors (R-093) stop at the graph-target resolve, before any restore or build.
    [Fact]
    public async Task Full_run_on_a_directory_without_a_project_file_exits_two_with_sy_graphAsync()
    {
        _ = Write("README.md", "readme");

        CheckRun run = await ToolHarness.RunAsync(MutateFull(_root, Path.Combine(_root, "out", "f.json")));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-test: SY-GRAPH: the directory has no / several project or solution files", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Full_run_on_a_directory_with_two_project_files_exits_two_with_sy_graphAsync()
    {
        _ = Write("a.sln", string.Empty);
        _ = Write("b.csproj", "<Project />");

        CheckRun run = await ToolHarness.RunAsync(MutateFull(_root, Path.Combine(_root, "out", "f.json")));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-test: SY-GRAPH: the directory has no / several project or solution files", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Full_run_on_a_file_that_is_not_a_solution_or_project_exits_two_with_sy_graphAsync()
    {
        string file = Write("notes.txt", "text");

        CheckRun run = await ToolHarness.RunAsync(MutateFull(file, Path.Combine(_root, "out", "f.json")));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-test: SY-GRAPH: ", run.Error, StringComparison.Ordinal);
        Assert.Contains("is not a solution or project file", run.Error, StringComparison.Ordinal);
    }
}
