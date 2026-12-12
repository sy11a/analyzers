using System.Reflection;
using System.Text.Json.Nodes;
using Sy11a.Lint.Cli.Profile;
using static Sy11a.Lint.Tests.ToolHarness;

namespace Sy11a.Lint.Tests;

/// <summary>
/// One temporary git repository (App -> Lib, a Profile.slnx, branches <c>base</c> and <c>work</c>) and a workspace
/// directory outside it with a valid gate.json, shared by the profile-mode (<c>check --changed --workspace</c>) tests.
/// </summary>
public sealed class ProfileRepoFixture : IAsyncLifetime
{
    // Redefines CoreCompile as empty, so the project never reaches Csc and the build logger records no compiled project for it.
    public const string NoCompileTargets = """
        <Project>
          <Target Name="CoreCompile" />
        </Project>
        """;

    private readonly PackedPolicy _policy;
    private readonly string _wrapper;

    public ProfileRepoFixture(PackedPolicy policy)
    {
        _policy = policy;
        // The repository sits one level below a wrapper that holds the NuGet.config (see PackedPolicy.WriteNuGetConfig).
        _wrapper = Path.Combine(E2eRoot.Path, "sy11a-lint-prof-" + Guid.NewGuid().ToString("N"));
        Root = Path.Combine(_wrapper, "repo");
        Workspace = Path.Combine(E2eRoot.Path, "sy11a-lint-prof-ws-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(Workspace);

        policy.ApplyFixture("Profile", Root);
        WriteGateJson();
    }

    public string Root { get; }

    /// <summary>
    /// The workspace directory, outside the repository.
    /// </summary>
    public string Workspace { get; }

    public string ReportsDirectory => Path.Combine(Workspace, "reports");

    /// <summary>
    /// A workspace of its own under <paramref name="home"/>, holding the fixture's gate.json, for a run that gives the tool a
    /// HOME of its own: the shared workspace lies outside that HOME under folders the account can write, which the gate refuses
    /// (#1447: outside $HOME a workspace's parents must be root's alone).
    /// </summary>
    public string WorkspaceUnder(string home)
    {
        string workspace = Directory.CreateDirectory(Path.Combine(home, "workspace")).FullName;
        File.Copy(Path.Combine(Workspace, "gate.json"), Path.Combine(workspace, "gate.json"), overwrite: true);
        return workspace;
    }

    public string BaselineSha { get; private set; } = string.Empty;

    /// <summary>
    /// The shared scenario runs of the one test class this fixture belongs to (#864).
    /// </summary>
    public ScenarioRuns Runs { get; } = new();

    public async ValueTask InitializeAsync()
    {
        await Git.InitAsync(Root);
        _ = await Git.RunAsync(Root, "add", "-A");
        _ = await Git.RunAsync(Root, "commit", "-q", "-m", "initial");
        BaselineSha = await Git.RunAsync(Root, "rev-parse", "HEAD");
        _ = await Git.RunAsync(Root, "branch", "base", BaselineSha);
        _ = await Git.RunAsync(Root, "checkout", "-q", "-b", "work");
    }

    /// <summary>
    /// Back to the initial commit on <c>work</c> with <c>base</c> at the same commit, the working tree clean (ignored
    /// bin/obj stay, so the next build is incremental), a valid gate.json and no reports.
    /// </summary>
    public async Task ResetAsync()
    {
        _ = await Git.RunAsync(Root, "checkout", "-q", "-f", "-B", "work", BaselineSha);
        _ = await Git.RunAsync(Root, "branch", "-f", "base", BaselineSha);
        _ = await Git.RunAsync(Root, "reset", "-q", "--hard", BaselineSha);
        _ = await Git.RunAsync(Root, "clean", "-fdq");
        WriteGateJson();
        if (!Directory.Exists(ReportsDirectory))
        {
            return;
        }

        Directory.Delete(ReportsDirectory, recursive: true);
    }

    public string FullPath(string relativePath) => Path.Combine(Root, relativePath);

    public void Write(string relativePath, string content)
    {
        string full = FullPath(relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    public string Read(string relativePath) => File.ReadAllText(FullPath(relativePath));

    public string[] ReadLines(string relativePath) => File.ReadAllLines(FullPath(relativePath));

    public void WriteLines(string relativePath, IEnumerable<string> lines)
        => File.WriteAllText(FullPath(relativePath), string.Join('\n', lines) + "\n");

    /// <summary>
    /// Replaces <paramref name="oldText"/> with <paramref name="newText"/> on the first line of the file that holds it.
    /// </summary>
    public void EditLine(string relativePath, string oldText, string newText)
    {
        List<string> lines = [.. ReadLines(relativePath)];
        int index = lines.FindIndex(l => l.Contains(oldText, StringComparison.Ordinal));
        Assert.True(index >= 0, $"'{oldText}' is not in {relativePath}.");
        lines[index] = lines[index].Replace(oldText, newText, StringComparison.Ordinal);
        WriteLines(relativePath, lines);
    }

    /// <summary>
    /// Commits the working tree on <c>work</c> and moves <c>base</c> to it, so the next change is measured from there.
    /// </summary>
    public async Task CommitOnBaseAsync(string message)
    {
        string[][] commands = [["add", "-A"], ["commit", "-q", "-m", message], ["branch", "-f", "base", "HEAD"]];
        foreach (string[] command in commands)
        {
            _ = await Git.RunAsync(Root, command);
        }
    }

    /// <summary>
    /// Writes the workspace's gate.json: valid unless <paramref name="mutate"/> changes it.
    /// </summary>
    public void WriteGateJson(Action<JsonObject>? mutate = null)
    {
        JsonObject gate = ValidGateJson(Root);
        mutate?.Invoke(gate);
        File.WriteAllText(Path.Combine(Workspace, "gate.json"), gate.ToJsonString());
    }

    public static JsonObject ValidGateJson(string repository)
    {
        return new JsonObject
        {
            ["repository"] = repository,
            ["targetBranch"] = "base",
            ["build"] = new JsonObject { ["tool"] = "dotnet", ["solution"] = "Profile.slnx" },
            ["engine"] = new JsonObject { ["version"] = RunningEngineVersion() },
        };
    }

    /// <summary>
    /// The version gate.json's <c>engine.version</c> must equal (#293, R-002): the lint assembly's informational version without
    /// its <c>+metadata</c> suffix, falling back to the assembly version, then to <c>0.0.0</c>. Spelled out here, as the
    /// expected value the gate's own computation is held to; the support layer does not reach the gate's workspace namespace.
    /// </summary>
    public static string RunningEngineVersion()
    {
        Assembly lint = typeof(InjectPackages).Assembly;
        string? informational = lint.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        string version = string.IsNullOrEmpty(informational) ? lint.GetName().Version?.ToString() ?? "0.0.0" : informational;
        int metadataAt = version.IndexOf('+', StringComparison.Ordinal);
        return metadataAt < 0 ? version : version[..metadataAt];
    }

    /// <summary>
    /// Runs <c>check --changed --workspace &lt;ws&gt;</c> with <paramref name="extraArguments"/> and parses the report it names.
    /// </summary>
    public async Task<ProfileRun> CheckAsync(params string[] extraArguments)
    {
        ToolRun run = await RunAsync(["check", "--changed", "--workspace", Workspace, .. extraArguments], _policy.Environment);
        string[] lines = run.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? reportLine = lines.LastOrDefault(l => l.StartsWith("report: ", StringComparison.Ordinal));
        Assert.True(reportLine is not null, "no 'report: <path>' line on stdout." + Environment.NewLine + run.Describe());
        string jsonPath = reportLine["report: ".Length..];
        Assert.True(File.Exists(jsonPath), $"the report {jsonPath} does not exist." + Environment.NewLine + run.Describe());
        string json = await File.ReadAllTextAsync(jsonPath, TestContext.Current.CancellationToken);
        return new ProfileRun(run, jsonPath, JsonNode.Parse(json)!);
    }

    /// <summary>
    /// The environment of a raw run of the tool against this fixture (<see cref="ToolHarness.RunAsync"/>): the packed policy's
    /// environment with <paramref name="extraEnvironment"/> added over it. A raw run is the process result as it is: for a
    /// workspace that must write no report (<c>check --changed --workspace &lt;ws&gt;</c>) and for <c>check --census</c>.
    /// </summary>
    public IReadOnlyDictionary<string, string> ToolEnvironment(IReadOnlyDictionary<string, string>? extraEnvironment = null)
    {
        Dictionary<string, string> environment = new(_policy.Environment, StringComparer.Ordinal);
        if (extraEnvironment is not null)
        {
            foreach (KeyValuePair<string, string> entry in extraEnvironment)
            {
                environment[entry.Key] = entry.Value;
            }
        }

        return environment;
    }

    public string CensusDirectory => Path.Combine(Workspace, "census");

    public ValueTask DisposeAsync()
    {
        foreach (string directory in new[] { _wrapper, Workspace })
        {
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

        return ValueTask.CompletedTask;
    }
}
