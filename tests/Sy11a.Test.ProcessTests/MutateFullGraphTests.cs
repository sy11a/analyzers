using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Arch.Tests;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Tests;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// `CommonSteps.PrepareFullGraphAsync` and `MutateFullCommand` (R-093) with a fake `dotnet` script in place of the
// real one: the script stands for `dotnet restore` and `dotnet msbuild` (the graph read), so no real restore runs.
// The real-process counterparts live in the end-to-end tests. Since #1369 S4-1b the restore runs in the gate's tool restore
// sandbox under the row's own sandbox decision (TestSandboxDecision), so the fake `dotnet` runs inside bwrap for its restore
// (its directory, inside the repository, is bound read-only as the trusted dotnet's), and since #1369 S4-2b for the graph read
// too (the gate's tool load sandbox: it writes into the read's own run directory, which the host copies back into the temp
// root's graph folder); the rows skip on a host without a trusted, working bwrap, setpriv, unshare and pasta (RestoreSandboxHost).
[Collection(ConsoleCollection.Name)]
[SupportedOSPlatform("linux")]
public sealed class MutateFullGraphTests : IDisposable
{
    private const string RestoreFailsScript = "echo \"NU1101: no package\"\nexit 7\n";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Target => _temp.WriteFile("Lib.slnx", "<Solution />");

    private string TempRoot => _temp.Combine("tool-temp");

    private string TestProjectPath => _temp.Combine("src", "Lib.Tests", "Lib.Tests.csproj");

    private string ProductionProjectPath => _temp.Combine("src", "Lib", "Lib.csproj");

    private string WriteFakeDotnet(string body) => InProcessRun.WriteExecutable(_temp.Combine("fakebin", "dotnet"), "#!/bin/sh\n" + body);

    private string RestoreFails() => WriteFakeDotnet(RestoreFailsScript);

    private string GraphReadFails()
    {
        return WriteFakeDotnet("""
            if [ "$1" = "restore" ]; then exit 0; fi
            echo "msbuild boom"
            exit 3
            """);
    }

    // Restore succeeds; the msbuild call writes the files the targets file would: a reference list and a facts file
    // per project (the test project references the production project).
    private string GraphRead(string tier)
    {
        return WriteFakeDotnet($$"""
            if [ "$1" = "restore" ]; then exit 0; fi
            for arg in "$@"; do
              case "$arg" in
                -p:{{TestGraphProtocol.RunDirProperty}}=*) dir="${arg#-p:{{TestGraphProtocol.RunDirProperty}}=}" ;;
              esac
            done
            printf '%s\n' "{{TestProjectPath}}" "{{ProductionProjectPath}}" > "$dir/test.ref.txt"
            printf '%s\n' "{{ProductionProjectPath}}" > "$dir/prod.ref.txt"
            printf '%s\n' "project={{TestProjectPath}}" "isTestProject=true" "isTestingPlatformApplication=" "tier={{tier}}" "targetPath=/x/Lib.Tests.dll" "targetFrameworks=" > "$dir/test.test.txt"
            printf '%s\n' "project={{ProductionProjectPath}}" "isTestProject=" "isTestingPlatformApplication=" "tier=" "targetPath=/x/Lib.dll" "targetFrameworks=" > "$dir/prod.test.txt"
            """);
    }

    // `--full` records the repository HEAD, so the temp directory is made a git repository with one commit.
    private async Task<string> InitRepositoryAsync()
    {
        await Git.InitAsync(_temp.Path);
        _ = await Git.RunAsync(_temp.Path, "add", "-A");
        _ = await Git.RunAsync(_temp.Path, "commit", "-q", "-m", "initial");
        return await Git.RunAsync(_temp.Path, "rev-parse", "HEAD");
    }

    private async Task<(int ExitCode, string Stderr, string Head)> RunMutateFullAsync(string dotnetPath, string? output)
    {
        string target = Target;
        string head = await InitRepositoryAsync();
        (int exitCode, string stderr) = await InSandboxAsync(async sandbox => await MutateFullCommand.RunAsync(
            target, TempRoot, output, _temp.Path, _temp.Path, sandbox, dotnetPath, shard: null, timeBudget: null, TestContext.Current.CancellationToken));
        return (exitCode, stderr, head);
    }

    // `mutate --full` with `dotnetPath`, asserted to fail with exit 2: its stderr.
    private async Task<string> FailedMutateFullAsync(string dotnetPath)
    {
        (int exitCode, string stderr, _) = await RunMutateFullAsync(dotnetPath, output: null);
        Assert.Equal(2, exitCode);
        return stderr;
    }

    // The full graph read of the row's target under a sandbox decision of its own.
    private async Task<(ProjectGraph? Graph, AffectedContextFailure? Failure)> PrepareFullGraphAsync(string dotnetPath)
    {
        string target = Target;
        ((ProjectGraph? graph, AffectedContextFailure? failure), _) = await InSandboxAsync(
            async sandbox => await CommonSteps.PrepareFullGraphAsync(target, TempRoot, _temp.Path, sandbox, dotnetPath, TestContext.Current.CancellationToken));
        return (graph, failure);
    }

    // The full graph read, asserted to fail with `kind` and no change set: the failure.
    private async Task<AffectedContextFailure> FailedGraphAsync(string dotnetPath, AffectedContextFailureKind kind)
    {
        (ProjectGraph? graph, AffectedContextFailure? failure) = await PrepareFullGraphAsync(dotnetPath);
        Assert.Null(graph);
        AffectedContextFailure failed = Assert.IsType<AffectedContextFailure>(failure);
        Assert.Equal(kind, failed.Kind);
        Assert.Null(failed.ChangeSet);
        return failed;
    }

    // `run` under a sandbox decision of the row's own repository (disposed after it), with stderr captured; the row skips on
    // a host without the restore sandbox.
    private async Task<(T Result, string Stderr)> InSandboxAsync<T>(Func<TestSandboxDecision, Task<T>> run)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_temp.Path);
        using TestSandboxDecision sandbox = new(_temp.Path);
        return await StderrCapture.RunAsync(async () => await run(sandbox));
    }

    [Fact]
    public async Task PrepareFullGraph_RestoreFailure_CarriesNoChangeSetAsync()
    {
        AffectedContextFailure failure = await FailedGraphAsync(RestoreFails(), AffectedContextFailureKind.Restore);

        Assert.Null(failure.TestChangeFindings);
        Assert.Equal(7, failure.RestoreResult!.ExitCode);
        Assert.Contains("NU1101", failure.RestoreResult.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MutateFull_RestoreFailure_WritesSyBuildAndExitsTwoAsync()
    {
        string stderr = await FailedMutateFullAsync(RestoreFails());

        Assert.Contains("sy11a-test: SY-BUILD: the restore failed (exit 7). Output tail:", stderr, StringComparison.Ordinal);
        Assert.Contains("NU1101", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrepareFullGraph_GraphReadFailure_CarriesNoChangeSetAsync()
    {
        AffectedContextFailure failure = await FailedGraphAsync(GraphReadFails(), AffectedContextFailureKind.Graph);

        Assert.Null(failure.RestoreResult);
        Assert.Contains("dotnet msbuild failed (exit 3)", failure.Exception!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MutateFull_GraphReadFailure_WritesSyGraphAndExitsTwoAsync()
    {
        string stderr = await FailedMutateFullAsync(GraphReadFails());

        Assert.Contains("sy11a-test: SY-GRAPH: dotnet msbuild failed (exit 3)", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrepareFullGraph_OneTestAndOneProductionProject_ReturnsTheGraphAndTheFactsAsync()
    {
        (ProjectGraph? graph, AffectedContextFailure? failure) = await PrepareFullGraphAsync(GraphRead("small"));

        Assert.Null(failure);
        Assert.NotNull(graph);
        Assert.Equal([ProductionProjectPath], graph.DirectReferences(TestProjectPath));
        Assert.Equal(2, graph.Projects.Count);

        IReadOnlyList<TestProjectFacts> facts = TestFactsReader.Read(CommonSteps.GraphDirectoryOf(TempRoot));
        Assert.Equal(2, facts.Count);
        TestProjectFacts test = Assert.Single(facts, f => string.Equals(f.IsTestProject, "true", StringComparison.Ordinal));
        Assert.Equal(TestProjectPath, test.ProjectPath);
        Assert.Equal("small", test.Tier);
    }

    [Fact]
    public async Task MutateFull_OnlyALargeTestProject_WritesTheSkippedListAndInstallsNothingAsync()
    {
        string output = _temp.Combine("out", "f.json");

        (int exitCode, string stderr, string head) = await RunMutateFullAsync(GraphRead("large"), output);

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("Stryker", stderr, StringComparison.Ordinal);
        Assert.Equal(
            "survivors: 0, survivedMutants: 0, survivedLines: 0, droppedByCap: 0, noFastTest: 0, runs: 0, modules: 0, skipped large: 1",
            stderr.Trim());
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
        JsonElement root = document.RootElement;
        Assert.Equal(["Lib.Tests"], root.GetProperty("skippedLarge").EnumerateArray().Select(e => e.GetString()), StringComparer.Ordinal);
        Assert.Equal(head, root.GetProperty("head").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("base").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("baseRef").ValueKind);
        Assert.Empty(root.GetProperty("runs").EnumerateArray());
        Assert.Empty(root.GetProperty("survivors").EnumerateArray());
    }
}
