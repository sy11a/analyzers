using System.Globalization;
using Sy11a.Lint.Tests;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// #204: `sy11a-test check` on a clone that was never restored. The tool restores before it reads the project graph,
/// so the test projects are found (--affected and --full); a restore that fails stops the run with exit 2. Each
/// scenario clones the fixture repository into its own directory (no obj/, no bin/); the clone source stays untouched.
/// </summary>
public sealed class FreshCloneEndToEndTests : IClassFixture<GateRepoFixture>, IDisposable
{
    private const string LargeTest = "src/Lib.LargeTests/PlainTests.cs";

    private readonly GateRepoFixture _source;
    private readonly PackedPolicy _policy;
    private readonly List<string> _wrappers = [];
    private int _runs;

    public FreshCloneEndToEndTests(GateRepoFixture source, PackedPolicy policy)
    {
        _source = source;
        _policy = policy;
    }

    // The change touches the large test project only; the clone has nothing restored, and the graph read must still
    // find that project (before the fix it read an empty graph: "0 project(s)", exit 0, nothing run).
    [Fact]
    public async Task Affected_run_on_an_unrestored_clone_runs_the_touched_test_projectAsync()
    {
        await GateToolHarness.RequireDockerAsync();
        string root = await CloneAsync();
        Assert.False(Directory.Exists(Path.Combine(root, "src", "Lib", "obj")), "the clone must start unrestored");

        await File.AppendAllTextAsync(Path.Combine(root, LargeTest), "// edit" + Environment.NewLine, TestContext.Current.CancellationToken);
        _ = await Git.RunAsync(root, "add", "-A");
        _ = await Git.RunAsync(root, "commit", "-q", "-m", "change");

        CheckRun run = await ToolHarness.RunAsync(Check(root, "--affected", "--base", "origin/master"));

        Assert.DoesNotContain("0 project(s)", run.Output, StringComparison.Ordinal);
        Assert.Contains("Lib.LargeTests", run.Output, StringComparison.Ordinal);
        string runDirectory = Path.Combine(root, "artifacts", "sy11a-test", "run");
        Assert.True(Directory.Exists(runDirectory), "no results directory: nothing ran." + Environment.NewLine + run.Describe());
        Assert.NotEmpty(Directory.GetFiles(runDirectory, "*.trx", SearchOption.AllDirectories));

        // The touched project's only test passes: exit 0 and no failure or flaky finding.
        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Empty(run.Results("SYT-FAIL"));
        Assert.Empty(run.Results("SYT-FLAKY"));
    }

    // --full on an unrestored clone runs every test project of the fixture, one results directory each.
    [Fact]
    public async Task Full_run_on_an_unrestored_clone_runs_every_test_projectAsync()
    {
        await GateToolHarness.RequireDockerAsync();
        string root = await CloneAsync();

        CheckRun run = await ToolHarness.RunAsync(Check(root, "--full"));

        Assert.DoesNotContain("0 project(s)", run.Output, StringComparison.Ordinal);
        string runDirectory = Path.Combine(root, "artifacts", "sy11a-test", "run");
        Assert.True(Directory.Exists(runDirectory), "no results directory: nothing ran." + Environment.NewLine + run.Describe());
        foreach (string project in new[] { "Lib.SmallTests", "Lib.MediumTests", "Lib.LargeTests" })
        {
            Assert.True(
                Directory.GetFiles(runDirectory, "*.trx", SearchOption.AllDirectories).Any(f => f.Contains(project, StringComparison.Ordinal)),
                $"no TRX for {project}." + Environment.NewLine + run.Describe());
        }

        Assert.Contains("## Test pyramid (report only)", run.Output, StringComparison.Ordinal);
        Assert.Contains("## Small candidates (report only)", run.Output, StringComparison.Ordinal);
    }

    // A package that no source has makes the restore fail, offline and deterministically (the clone's NuGet.config has
    // only local sources). Exit 2, an SY-BUILD problem, and no graph read, no build and no run.
    [Fact]
    public async Task Failed_restore_stops_the_run_before_anything_runsAsync()
    {
        string root = await CloneAsync();
        OnlyLocalSources(root);
        await InsertIntoItemGroupAsync(root, "Directory.Packages.props", "<PackageVersion Include=\"Sy11a.Missing.Package\" Version=\"1.2.3\" />");
        await InsertIntoItemGroupAsync(root, "Directory.Build.props", "<PackageReference Include=\"Sy11a.Missing.Package\" />");
        _ = await Git.RunAsync(root, "add", "-A");
        _ = await Git.RunAsync(root, "commit", "-q", "-m", "change");

        CheckRun run = await ToolHarness.RunAsync(Check(root, "--affected", "--base", "origin/master"));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.True(run.Output.Contains("SY-BUILD", StringComparison.Ordinal), run.Describe());
        Assert.True(run.Output.Contains("the restore failed", StringComparison.Ordinal), run.Describe());
        Assert.False(Directory.Exists(Path.Combine(root, "artifacts", "sy11a-test", "run")), "a results directory exists although the restore failed." + Environment.NewLine + run.Describe());
        Assert.Empty(Directory.GetFiles(root, "*.trx", SearchOption.AllDirectories));
    }

    public void Dispose()
    {
        foreach (string wrapper in _wrappers)
        {
            try
            {
                Directory.Delete(wrapper, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    // A clone of the fixture repository at its initial commit, origin/master on the same commit, with the NuGet.config
    // one level above it (as the fixture has it). Nothing is restored or built.
    private async Task<string> CloneAsync()
    {
        string wrapper = Path.Combine(Path.GetTempPath(), "sy11a-test-e2e-fresh-" + Guid.NewGuid().ToString("N"));
        _wrappers.Add(wrapper);
        _ = Directory.CreateDirectory(wrapper);
        string root = Path.Combine(wrapper, "repo");

        _ = await Git.RunAsync(wrapper, "clone", "-q", _source.Root, root);
        _ = await Git.RunAsync(root, "config", "user.name", "Test");
        _ = await Git.RunAsync(root, "config", "user.email", "test@example.test");
        _ = await Git.RunAsync(root, "config", "commit.gpgsign", "false");
        _ = await Git.RunAsync(root, "checkout", "-q", "-f", "-B", "master", _source.InitialSha);
        _ = await Git.RunAsync(root, "update-ref", "refs/remotes/origin/master", _source.InitialSha);
        _policy.WriteNuGetConfig(root);
        return root;
    }

    private static async Task InsertIntoItemGroupAsync(string root, string file, string item)
    {
        string path = Path.Combine(root, file);
        string content = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        Assert.Contains("</ItemGroup>", content, StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, content.Replace("</ItemGroup>", item + "</ItemGroup>", StringComparison.Ordinal), TestContext.Current.CancellationToken);
    }

    // Drops nuget.org from the NuGet.config above the clone: the missing package then has nowhere to come from, and the
    // restore fails at once without a network.
    private static void OnlyLocalSources(string root)
    {
        string path = Path.Combine(Path.GetDirectoryName(root) ?? root, "NuGet.config");
        string[] lines = File.ReadAllLines(path);
        string[] kept = [.. lines.Where(l => !l.Contains("nuget.org", StringComparison.Ordinal))];
        Assert.True(kept.Length < lines.Length, "the NuGet.config has no nuget.org entry to drop");
        File.WriteAllLines(path, kept);
    }

    // `sy11a-test check` on the clone, SARIF written next to it, in the packed policy's environment.
    private GateRun Check(string root, params string[] arguments)
    {
        string sarifPath = Path.Combine(Path.GetDirectoryName(root) ?? root, string.Create(CultureInfo.InvariantCulture, $"check-{++_runs}.sarif"));
        return new GateRun(root, ["check", .. arguments, root, "--output", sarifPath], _policy.Environment, sarifPath);
    }
}
