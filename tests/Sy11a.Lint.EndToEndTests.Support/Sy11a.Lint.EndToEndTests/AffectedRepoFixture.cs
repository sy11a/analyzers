using System.Globalization;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.EndToEndTests;

/// <summary>
/// One temporary git repository (Lib, App -> Lib, Other, an .slnx) shared by the affected-mode tests.
/// </summary>
public sealed class AffectedRepoFixture : IAsyncLifetime
{
    private readonly PackedPolicy _policy;
    private readonly string _wrapper;
    private int _runs;

    public AffectedRepoFixture(PackedPolicy policy)
    {
        _policy = policy;
        // The repository sits one level below a wrapper that holds the NuGet.config (see PackedPolicy.WriteNuGetConfig).
        _wrapper = Path.Combine(E2eRoot.Path, "sy11a-lint-aff-" + Guid.NewGuid().ToString("N"));
        Root = Path.Combine(_wrapper, "repo");
        OutputDirectory = Path.Combine(E2eRoot.Path, "sy11a-lint-aff-out-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(OutputDirectory);

        // The repository consumes the packed Sy11a.Analyzers (Directory.Build.props + NuGet.config), as a consumer does.
        policy.ApplyFixture("Affected", Root);
    }

    public async ValueTask InitializeAsync()
    {
        await Git.InitAsync(Root);
        _ = await Git.RunAsync(Root, "add", "-A");
        _ = await Git.RunAsync(Root, "commit", "-q", "-m", "initial");
        await Git.SetOriginHeadAsync(Root);
        BaselineSha = await Git.RunAsync(Root, "rev-parse", "HEAD");
    }

    public string Root { get; }

    public string BaselineSha { get; private set; } = string.Empty;

    /// <summary>
    /// The shared scenario runs of the one test class this fixture belongs to (#864).
    /// </summary>
    public ScenarioRuns Runs { get; } = new();

    public string OutputDirectory { get; }

    /// <summary>
    /// Back to the initial commit (a fixed SHA, not a ref a test may move): origin/master and master point at it,
    /// the working tree is clean and origin/HEAD is set.
    /// </summary>
    public async Task ResetAsync()
    {
        _ = await Git.RunAsync(Root, "update-ref", "refs/remotes/origin/master", BaselineSha);
        _ = await Git.RunAsync(Root, "checkout", "-q", "-f", "-B", "master", BaselineSha);
        _ = await Git.RunAsync(Root, "clean", "-fdq");
        _ = await Git.RunAsync(Root, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/master");
    }

    public string FullPath(string relativePath) => Path.Combine(Root, relativePath);

    public void Append(string relativePath) => File.AppendAllText(FullPath(relativePath), "// edit" + Environment.NewLine);

    /// <summary>
    /// Adds a comment to the root Directory.Build.props: a change that sends <c>--affected</c> to a full check.
    /// </summary>
    public void ChangeRootBuildProps()
        => Write("Directory.Build.props", File.ReadAllText(FullPath("Directory.Build.props")).Replace("</Project>", "  <!-- changed -->\n</Project>", StringComparison.Ordinal));

    public void Write(string relativePath, string content)
    {
        string full = FullPath(relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    /// <summary>
    /// Runs <c>check</c> with <paramref name="arguments"/> on <paramref name="target"/> (a path under the repository; the
    /// repository root when null), with <paramref name="extraEnvironment"/> (for example TMPDIR) added to the packed
    /// policy's environment, and reads the run's own SARIF file.
    /// </summary>
    public async Task<ToolRun> CheckAsync(IReadOnlyList<string> arguments, string? target = null, IReadOnlyDictionary<string, string>? extraEnvironment = null)
    {
        Dictionary<string, string> environment = new(_policy.Environment, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> pair in extraEnvironment ?? new Dictionary<string, string>(StringComparer.Ordinal))
        {
            environment[pair.Key] = pair.Value;
        }

        string sarifPath = Path.Combine(OutputDirectory, string.Create(CultureInfo.InvariantCulture, $"check-{++_runs}.sarif"));
        ToolRun run = await RunAsync(["check", .. arguments, target ?? Root, "--output", sarifPath], environment, workingDirectory: Root);
        return LoadSarif(run, sarifPath);
    }

    /// <summary>
    /// Commits everything in the working tree and moves origin/master there, so the next edit is the only change against the base.
    /// </summary>
    public async Task CommitAsBaseAsync(string message)
    {
        _ = await Git.RunAsync(Root, "add", "-A");
        _ = await Git.RunAsync(Root, "commit", "-q", "-m", message);
        _ = await Git.RunAsync(Root, "update-ref", "refs/remotes/origin/master", "HEAD");
    }

    public ValueTask DisposeAsync()
    {
        foreach (string? directory in new[] { _wrapper, OutputDirectory })
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        return ValueTask.CompletedTask;
    }
}
