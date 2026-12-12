using System.Text.Json.Nodes;
using Sy11a.Arch.Cli;
using Sy11a.Gate.Workspace;

namespace Sy11a.Arch.Tests;

/// <summary>
/// One temporary git repository (project <c>App</c>, solution <c>Fixture.slnx</c>, no <c>architecture.yaml</c>) and a workspace
/// directory outside it with a valid <c>gate.json</c>, for the profile-mode (<c>--workspace</c>) tests of <c>init</c>, <c>diagram</c> and <c>debt</c>.
/// </summary>
public sealed class ProfileWorkspaceFixture : IDisposable
{
    /// <summary>
    /// The default project file of the fixture's <c>App</c>.
    /// </summary>
    public const string DefaultProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <Nullable>enable</Nullable>
            <ImplicitUsings>disable</ImplicitUsings>
          </PropertyGroup>
        </Project>
        """;

    private readonly TempDirectory _repository = new();

    private readonly TempDirectory _workspace = new();

    private string? WorkspaceUnderHome { get; set; }

    private ProfileWorkspaceFixture()
    {
    }

    public string Repository => _repository.Path;

    /// <summary>
    /// The workspace directory, outside the repository: the temporary one, or the one <see cref="MoveWorkspaceUnder"/> made.
    /// </summary>
    public string Workspace => WorkspaceUnderHome ?? _workspace.Path;

    public static async Task<ProfileWorkspaceFixture> CreateAsync(string project, string source, CancellationToken cancellationToken)
    {
        ProfileWorkspaceFixture fixture = new();
        _ = fixture._repository.WriteFile("App/App.csproj", project);
        _ = fixture._repository.WriteFile("App/Code.cs", source);
        _ = fixture._repository.WriteFile("Fixture.slnx", "<Solution>\n  <Project Path=\"App/App.csproj\" />\n</Solution>\n");
        await ReportFixtures.GitAsync(fixture._repository, cancellationToken, "init", "-q");
        fixture.WriteGateJson(fixture.Workspace);
        return fixture;
    }


    /// <summary>
    /// Moves the workspace to a directory of its own under <paramref name="home"/>, carrying the files written into it so far
    /// (gate.json, and architecture.yaml when written); <see cref="Workspace"/> names the new one from then on. For a run that
    /// gives the tool a HOME of its own: the temporary workspace lies outside that HOME under folders the account can write,
    /// which the gate refuses (#1447: outside $HOME a workspace's parents must be root's alone).
    /// </summary>
    public void MoveWorkspaceUnder(string home)
    {
        string workspace = Directory.CreateDirectory(Path.Combine(home, "workspace")).FullName;
        foreach (string file in Directory.GetFiles(Workspace))
        {
            File.Copy(file, Path.Combine(workspace, Path.GetFileName(file)), overwrite: true);
        }

        WorkspaceUnderHome = workspace;
    }

    /// <summary>
    /// A project that compiles <c>Code.cs</c> only when <c>Configuration</c> is <c>Debug</c>.
    /// </summary>
    public static string ProjectDroppingCodeInRelease()
        => DefaultProject.Replace("</Project>", "  <ItemGroup Condition=\"'$(Configuration)' == 'Release'\">\n    <Compile Remove=\"Code.cs\" />\n  </ItemGroup>\n</Project>", StringComparison.Ordinal);

    /// <summary>
    /// Writes a valid gate.json into <paramref name="workspaceDirectory"/> (which may lie inside the repository); <paramref name="mutate"/> may change it.
    /// </summary>
    public void WriteGateJson(string workspaceDirectory, Action<JsonObject>? mutate = null)
    {
        JsonObject gate = new()
        {
            ["repository"] = Repository,
            ["targetBranch"] = "base",
            ["build"] = new JsonObject { ["tool"] = "dotnet", ["solution"] = "Fixture.slnx" },
            ["engine"] = new JsonObject { ["version"] = WorkspaceEngine.VersionOf(typeof(CliRoot).Assembly) },
        };
        mutate?.Invoke(gate);
        _ = Directory.CreateDirectory(workspaceDirectory);
        File.WriteAllText(Path.Combine(workspaceDirectory, "gate.json"), gate.ToJsonString());
    }

    /// <summary>
    /// Writes (or overwrites) a file of the repository's working tree.
    /// </summary>
    public void WriteRepositoryFile(string relativePath, string content) => _ = _repository.WriteFile(relativePath, content);

    /// <summary>
    /// Writes the workspace's <c>architecture.yaml</c>.
    /// </summary>
    public void WriteManifest(string yaml) => File.WriteAllText(Path.Combine(Workspace, "architecture.yaml"), yaml);

    /// <summary>
    /// Commits everything written so far (ignoring <c>bin</c> and <c>obj</c>) and points the branch <c>base</c>, gate.json's <c>targetBranch</c>, at it.
    /// </summary>
    public async Task CommitBaseAsync(CancellationToken cancellationToken)
    {
        _ = _repository.WriteFile(".gitignore", "bin/\nobj/\n");
        await ReportFixtures.CommitAllAsync(_repository, "base", cancellationToken);
        await GitAsync(cancellationToken, "branch", "base");
    }

    /// <summary>
    /// Runs git in the repository and fails the test when it does not exit with 0.
    /// </summary>
    public async Task GitAsync(CancellationToken cancellationToken, params string[] arguments)
    {
        CommandRun run = await CommandRunner.RunAsync("git", arguments, Repository, CommandRunner.NoEnvironment, cancellationToken);
        Assert.True(run.ExitCode is 0, "git " + string.Join(' ', arguments) + Environment.NewLine + run.Describe());
    }

    /// <summary>
    /// The trimmed standard output of a git command in the repository.
    /// </summary>
    public async Task<string> GitOutputAsync(CancellationToken cancellationToken, params string[] arguments)
    {
        CommandRun run = await CommandRunner.RunAsync("git", arguments, Repository, new Dictionary<string, string>(StringComparer.Ordinal), cancellationToken);
        Assert.True(run.ExitCode is 0, run.Describe());
        return run.Output.Trim();
    }

    /// <summary>
    /// Runs <c>check --changed --workspace</c> on this fixture's workspace (with <paramref name="extraArguments"/>) in this process
    /// and reads the one arch report the run wrote.
    /// </summary>
    internal async Task<(CommandRun Run, JsonNode Report)> CheckChangedAsync(CancellationToken cancellationToken, params string[] extraArguments)
    {
        CommandRun run = await WorkspaceRunner.RunAsync(cancellationToken, ["check", "--changed", "--workspace", Workspace, .. extraArguments]);
        string path = Assert.Single(Directory.GetFiles(Path.Combine(Workspace, "reports"), "*-arch.json"));
        JsonNode report = JsonNode.Parse(await File.ReadAllTextAsync(path, cancellationToken))!;
        return (run, report);
    }

    /// <summary>
    /// Runs <c>check --changed --workspace</c> as <see cref="CheckChangedAsync(CancellationToken, string[])"/> does and expects <paramref name="exitCode"/>; a
    /// different exit fails the row with the run described.
    /// </summary>
    internal async Task<(CommandRun Run, JsonNode Report)> CheckChangedAsync(int exitCode, CancellationToken cancellationToken, params string[] extraArguments)
    {
        (CommandRun run, JsonNode report) = await CheckChangedAsync(cancellationToken, extraArguments);
        Assert.True(run.ExitCode == exitCode, run.Describe());
        return (run, report);
    }

    /// <summary>
    /// The files and directories of the repository, except what the build and restore write (<c>bin</c>, <c>obj</c>) and git's own directory.
    /// </summary>
    public IReadOnlyList<string> RepositoryListing()
        => [.. ReportFixtures.Listing(_repository).Where(path => path is not ".git" && !path.StartsWith(".git/", StringComparison.Ordinal))];

    public void Dispose()
    {
        _repository.Dispose();
        _workspace.Dispose();
    }
}
