using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #923: the trust mode follows the build tool, never the record (CheckPipeline.RunBuildOnceAsync): the dotnet tool ran
/// the live logger, so the trust decisions use the recorded answers; the msbuild tool replays a binlog after the build,
/// so they use the lint-time probe. One recorded evidence file, two tools, one spelling the two modes decide differently.
/// The build is a fake dotnet that builds nothing, so the pipeline runs without a real build; the build attempt itself is
/// a private method, so the test reaches it by reflection.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class CheckPipelineTrustModeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-trust-mode-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task TheDotnetToolKeepsTheRawSpelling_AndTheMsbuildToolCollapsesItAsync()
    {
        string repository = Path.Combine(_root, "repo");
        string runDir = Path.Combine(_root, "run");
        _ = Directory.CreateDirectory(repository);
        _ = Directory.CreateDirectory(runDir);
        string fake = FakeDotnets.Install(_root, "exit 0");

        // The spelling: a `..` whose prefix is a plain directory, so the disk probe agrees and the collapse is safe.
        string spelled = Path.Combine(repository, "pkg", "sub", "..", "X.dll");
        _ = Directory.CreateDirectory(Path.Combine(repository, "pkg", "sub"));
        WriteRecord(repository, runDir, spelled);

        IReadOnlyList<CompiledProject> dotnet = await ProjectsAsync(BuildTool.Dotnet, repository, runDir, fake);
        IReadOnlyList<CompiledProject> msbuild = await ProjectsAsync(BuildTool.MsBuild, repository, runDir, fake);

        // The record says false, so the dotnet tool keeps the raw spelling; the msbuild tool ignores the record and
        // probes the disk, where the prefix is a plain directory, so it collapses.
        Assert.Equal([spelled], Assert.Single(dotnet).Analyzers);
        Assert.Equal([Path.Combine(repository, "pkg", "X.dll")], Assert.Single(msbuild).Analyzers);
    }

    // The record the logger wrote: one Csc task whose Analyzers item is the `..` spelling, with the build-time answer
    // for that spelling (false). The file is the same for both tools - only the mode differs.
    private static void WriteRecord(string repository, string runDir, string spelled)
    {
        BuildEvidenceTask csc = Csc("/sdk/Roslyn/Microsoft.Build.Tasks.CodeAnalysis.dll", "/sdk/Roslyn/bincore/csc", Parameter("Analyzers", spelled)) with
        {
            TrustPathAgreement = new Dictionary<string, bool>(StringComparer.Ordinal) { [spelled] = false },
        };
        BuildEvidenceProject project = Project(
            Path.Combine(repository, "App", "App.csproj"),
            "net10.0",
            [csc],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["MSBuildProjectDirectory"] = Path.Combine(repository, "App") });
        File.WriteAllText(Path.Combine(runDir, "build-evidence.json"), JsonSerializer.Serialize(Record([project]), BuildEvidence.SerializerOptions));
    }

    // One build attempt of the pipeline, with the fake dotnet as the child process: the projects the outcome carries are
    // what the mode decided about the recorded evidence.
    private async Task<IReadOnlyList<CompiledProject>> ProjectsAsync(BuildTool tool, string repository, string runDir, string fake)
    {
        BuildRequest request = BuildRequestBuilder.Full(
            repository,
            fake,
            new TrustRoots(Path.Combine(repository, "packages"), Path.Combine(repository, "dotnet"), sdkVersion: null, repository),
            target: Path.Combine(repository, "App.csproj"),
            tempRoot: _root,
            targetsPath: Path.Combine(repository, "lint.targets"),
            workingDirectory: repository) with
        {
            BuildTool = tool,
            MsBuildPath = fake,
        };

        MethodInfo runBuildOnce = typeof(CheckPipeline).GetMethod("RunBuildOnceAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        Task task = (Task)runBuildOnce.Invoke(null, [request, runDir, null, TestContext.Current.CancellationToken])!;
        await task;

        object outcome = task.GetType().GetProperty("Result")!.GetValue(task)!;
        return (IReadOnlyList<CompiledProject>)outcome.GetType().GetProperty("Projects")!.GetValue(outcome)!;
    }
}
