using Sy11a.Arch.Tests;
using Sy11a.Gate.Affected;
using Sy11a.Gate.GitProcess;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// A throw-away repository of SDK projects without package references, read by the real `dotnet restore` and
/// `dotnet msbuild` of the `--full` graph read (`CommonSteps.PrepareFullGraphAsync`), so no package source is needed.
/// Shared by the tests of the files `sy11a-test.targets` writes into the graph run dir (`.asmref.txt`, `.untested.txt`).
/// Since #1369 S4-1b the restore runs in the gate's tool restore sandbox under the repository's own sandbox decision
/// (<see cref="TestSandboxDecision"/>), which lives until the repository is disposed, so the run's packages folder the
/// restore wrote into obj/ outlives every read, and since #1369 S4-2b the graph read runs in the build sandbox under the same
/// decision; a host without a trusted, working bwrap, setpriv, unshare and pasta skips
/// the read (RestoreSandboxHost).
/// </summary>
internal sealed class GraphReadRepository : IDisposable
{
    /// <summary>
    /// The properties of a small-tier test project.
    /// </summary>
    public const string SmallTestProperties = "<IsTestProject>true</IsTestProject><Sy11aTestTier>small</Sy11aTestTier>";

    private readonly TempDirectory _temp = new();

    private readonly TestSandboxDecision _sandbox;

    public GraphReadRepository() => _sandbox = new TestSandboxDecision(_temp.Path);

    public string ToolTemp => _temp.Combine("tool-temp");

    public string GraphDirectory => CommonSteps.GraphDirectoryOf(ToolTemp);

    public void Dispose()
    {
        _sandbox.Dispose();
        _temp.Dispose();
    }

    /// <summary>
    /// A net10.0 SDK project file; <paramref name="properties"/> and <paramref name="items"/> are inner XML of one
    /// PropertyGroup and one ItemGroup.
    /// </summary>
    public static string ProjectXml(string properties = "", string items = "")
    {
        return $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                {properties}
              </PropertyGroup>
              <ItemGroup>
                {items}
              </ItemGroup>
            </Project>
            """;
    }

    /// <summary>
    /// The full path of `src/<paramref name="name"/>/<paramref name="name"/>.csproj`.
    /// </summary>
    public string Project(string name) => _temp.Combine("src", name, name + ".csproj");

    public string WriteFile(string relativePath, string content) => _temp.WriteFile(relativePath, content);

    /// <summary>
    /// Writes `src/<paramref name="name"/>/<paramref name="name"/>.csproj` with <paramref name="xml"/>.
    /// </summary>
    public void WriteProject(string name, string xml) => _ = _temp.WriteFile($"src/{name}/{name}.csproj", xml);

    /// <summary>
    /// Writes `Fixture.slnx` with the given `src/` projects and returns its full path.
    /// </summary>
    public string WriteSolution(params string[] projectNames)
    {
        string projects = string.Concat(projectNames.Select(n => $"  <Project Path=\"src/{n}/{n}.csproj\" />\n"));
        return _temp.WriteFile("Fixture.slnx", "<Solution>\n" + projects + "</Solution>\n");
    }

    /// <summary>
    /// Runs the full graph read over <paramref name="target"/> (a solution or project file); a failed read fails the test.
    /// </summary>
    public async Task<ProjectGraph> ReadTargetAsync(string target)
    {
        ProjectGraph? graph = await ReadFullGraphAsync(target, ToolTemp, _temp.Path, _sandbox);
        Assert.NotNull(graph);
        return graph;
    }

    /// <summary>
    /// The full graph read of <paramref name="target"/> in <paramref name="repository"/> into the temp root
    /// <paramref name="tempRoot"/>, its restore sandboxed under <paramref name="sandbox"/> (#1369 S4-1b); a failed read fails
    /// the test, and a host without the restore sandbox skips it. Shared with DesignTimeBuildTests.
    /// </summary>
    public static async Task<ProjectGraph?> ReadFullGraphAsync(string target, string tempRoot, string repository, TestSandboxDecision sandbox)
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(repository);
        ((ProjectGraph? graph, AffectedContextFailure? failure), string stderr) = await StderrCapture.RunAsync(
            async () => await CommonSteps.PrepareFullGraphAsync(target, tempRoot, repository, sandbox, DotnetHost.Resolve(), TestContext.Current.CancellationToken));
        Assert.True(failure is null, stderr + failure?.Exception?.Message + failure?.RestoreResult?.Output + failure?.SandboxRefusal);
        return graph;
    }
}
