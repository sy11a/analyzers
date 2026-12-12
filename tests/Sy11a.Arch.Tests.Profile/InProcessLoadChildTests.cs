using Microsoft.CodeAnalysis;
using Sy11a.Arch.Cli;
using Sy11a.Arch.Cli.Load.Child;
using Sy11a.Arch.SmallTests;
using Sy11a.Gate;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The load child's own code in this test process (#1369 S2b, plan section 1.1). The sandboxed child runs the plain tool, which
/// coverage does not see; these rows run the same code here, unsandboxed: the <c>__load</c> command over a restored fixture
/// (MSBuild registered by <c>ChildMSBuild</c>, the workspace load, the result written) read back by the parent's reader and
/// rebuilt; and the workspace load of a project entry with global properties, of an entry that cannot be opened and of a non-C#
/// project. MSBuild registers in the process environment: the class runs in the non-parallel environment collection.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class InProcessLoadChildTests : IAsyncLifetime
{
    private const string Nonce = "00112233445566778899AABBCCDDEEFF";

    private readonly TempDirectory _temp = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await InProcessMsBuild.RegisterAsync();

    public ValueTask DisposeAsync()
    {
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }

    // The whole child: the request read, MSBuild registered on the fixture's SDK, the solution loaded and compiled, the result
    // written, exit 0. The parent's reader accepts the result against the solution it read itself, and the rebuild gives App
    // and Core, App's compilation binding Core.Engine through its reference and the recorded evaluation answering App's
    // ProjectReference.
    [Fact]
    public async Task TheLoadChild_LoadsTheSolutionAndTheParentRebuildsItsAnswerAsync()
    {
        InProcessLoadChildRun run = await InProcessMsBuild.FirstRunAsync();
        Assert.True(run.Restore.ExitCode is 0, run.Describe());
        Assert.True(run.ExitCode is LoadChildProtocol.OkExit, run.Describe());
        IReadOnlyList<string> expected = await SolutionProjectFiles.ListAsync(run.Solution, Token);

        LoadBatchOutcome outcome = await LoadChildResults.ReadAsync(run.Invocation, run.Request, [expected], run.RunDirectory, new BuildProcessResult(LoadChildProtocol.OkExit, string.Empty), Token);

        Assert.True(outcome.Failure is null, outcome.Failure?.Reason);
        AssertRebuilt(Assert.Single(outcome.Loaded).Solution, run.Repository);
    }

    // A project entry is opened as a project (its references come with it), under the request's global properties; the
    // result carries the target's nonce.
    [Fact]
    public async Task AProjectEntryWithGlobalProperties_IsLoadedWithItsReferencesAsync()
    {
        InProcessLoadChildRun run = await InProcessMsBuild.FirstRunAsync();
        string app = Path.Combine(run.Repository, "App", "App.csproj");
        LoadRequest request = new(
            LoadRequest.CurrentSchema,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["Configuration"] = "Release" },
            [new LoadRequestTarget(app, _temp.Combine("load-result-0.json"), Nonce)]);

        ChildLoadOutcome outcome = await ChildWorkspaceLoad.LoadAllAsync(request, Token);

        Assert.True(outcome.Failure is null, outcome.Failure?.Reason);
        LoadResult result = Assert.Single(outcome.Results);
        Assert.Equal(Nonce, result.Nonce);
        Assert.Equal(LoadResultStatus.Ok, result.Status);
        Assert.Equal(2, result.Projects.Count);
        Assert.Contains(app, result.Paths, StringComparer.Ordinal);
    }

    // An entry MSBuildWorkspace cannot open fails the whole load (SY-LOAD) with no result.
    [Fact]
    public async Task AnEntryThatCannotBeOpened_FailsTheLoadWithNoResultAsync()
    {
        string missing = _temp.Combine("repo", "Gone.slnx");

        LoadOutcome.Failed failure = await FailedLoadAsync(missing);

        Assert.StartsWith($"could not open {missing}: ", failure.Reason, StringComparison.Ordinal);
    }

    // #1317: a Visual Basic project fails the load (SY-LOAD) and names the project; nothing of it reaches a result.
    [Fact]
    public async Task ANonCSharpProject_FailsTheLoadNamingTheProjectAsync()
    {
        string project = _temp.WriteFile("repo/Vb/Vb.vbproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n");

        LoadOutcome.Failed failure = await FailedLoadAsync(project);

        Assert.Contains("Vb.vbproj", failure.Reason, StringComparison.Ordinal);
    }

    // The workspace load of `entry`, asserted to fail the whole load (SY-LOAD) with no result.
    private async Task<LoadOutcome.Failed> FailedLoadAsync(string entry)
    {
        ChildLoadOutcome outcome = await ChildWorkspaceLoad.LoadAllAsync(Request(entry), Token);
        Assert.Empty(outcome.Results);
        return LoadFailures.Under(LoadOutcome.LoadRuleId, outcome.Failure);
    }

    // App and Core, App's compilation binding Core.Engine with no error, and App's recorded ProjectReference to Core.
    private static void AssertRebuilt(LoadedSolution solution, string repository)
    {
        Assert.Equal(["App", "Core"], solution.Projects.Select(static p => p.Name).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        LoadedProject app = Assert.Single(solution.Projects, static p => p.Name is "App");
        Assert.Empty(app.Compilation.GetDiagnostics(Token).Where(static d => d.Severity is DiagnosticSeverity.Error));
        Assert.NotNull(app.Compilation.GetTypeByMetadataName("Core.Engine"));
        EvaluatedProjectReference reference = Assert.Single(solution.Evaluation.Read(app.FilePath));
        Assert.Equal(Path.Combine(repository, "Core", "Core.csproj"), reference.TargetPath);
    }

    private LoadRequest Request(string entry)
        => new(LoadRequest.CurrentSchema, GlobalProperties: null, [new LoadRequestTarget(entry, _temp.Combine("load-result-0.json"), Nonce)]);
}
