using System.Runtime.Versioning;
using Sy11a.Gate.Affected;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1369 S4-2b (F4): the sandboxed graph read with a host graph directory (<see cref="ProjectGraphReader"/>'s
/// <c>hostGraphDirectory</c>, sy11a-test's TestGraphRead). After a read that exited 0 the run directory's regular files are
/// copied into the host directory, which is reset first (ToolRunOutput.CopyBack), and the graph is parsed there; a link or a
/// folder the read left is SY-GRAPH and is never followed, and nothing is copied then. A real bwrap runs a fake dotnet that
/// writes the read's output into the run directory it is handed (<c>-p:Sy11aTestRunDir=</c>) and exits 0. Linux only; the
/// rows skip on a host without a trusted, working bwrap. Vacuity: on 9033bcc4f the reader has no hostGraphDirectory
/// parameter (the class does not compile), and a planted link in the run directory was followed by the parse.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class ProjectGraphReaderHostGraphDirectoryTests : IDisposable
{
    private const string App = "/repo/src/App/App.csproj";

    private const string Lib = "/repo/src/Lib/Lib.csproj";

    private const string RunDirPrologue = "#!/bin/sh\nfor arg in \"$@\"; do case \"$arg\" in -p:Sy11aTestRunDir=*) dir=\"${arg#-p:Sy11aTestRunDir=}\" ;; esac; done\n";

    private readonly string _root = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-graph-host-dir-").FullName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string HostGraph => Path.Combine(_root, "host-graph");

    public void Dispose() => PlantedGit.RemoveQuietly(_root);

    // The fake dotnet in the fixture folder: it finds its run directory in its arguments (`$dir`), runs `body` and exits 0.
    private async Task<string> FakeDotnetAsync(string body)
    {
        string dotnet = Path.Combine(_root, "dotnet");
        await File.WriteAllTextAsync(dotnet, RunDirPrologue + body + "\nexit 0\n", Token);
        File.SetUnixFileMode(dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return dotnet;
    }

    // The sandboxed read of a fake dotnet that finds its run directory in its arguments and runs `body` (`$dir` is that
    // directory), into the host graph directory, which holds a stale reference list of an earlier read. The fixture folder is
    // the working directory and bound writable.
    private async Task<ProjectGraph> ReadAsync(string body)
    {
        string bubblewrap = await ToolPlanFixture.BubblewrapOrSkipAsync(_root, Token);
        string dotnet = await FakeDotnetAsync(body);
        await File.WriteAllTextAsync(Path.Combine(Directory.CreateDirectory(HostGraph).FullName, "stale.ref.txt"), "/repo/src/Stale/Stale.csproj\n", Token);
        return await ProjectGraphReader.RunAsync(
            Path.Combine(_root, "Fixture.slnx"), Path.Combine(_root, "run", "graph"), Path.Combine(_root, "sy11a-test.targets"), _root, dotnet,
            new BuildSandbox(ReadOnlyPaths: [], WritablePaths: [_root], bubblewrap), Token,
            "Sy11aTestListReferences", "Sy11aTestRunDir", environment: null, hostGraphDirectory: HostGraph);
    }

    // The read's reference list is copied back and parsed from the host directory; the stale list of the earlier read is gone.
    [Fact]
    public async Task TheOutputIsCopiedIntoTheResetHostDirectory_AndTheGraphIsReadThereAsync()
    {
        ProjectGraph graph = await ReadAsync($"printf '%s\\n' '{App}' '{Lib}' > \"$dir/app.ref.txt\"");

        Assert.Equal([Lib], graph.DirectReferences(App), StringComparer.Ordinal);
        Assert.DoesNotContain("/repo/src/Stale/Stale.csproj", graph.Projects, StringComparer.Ordinal);
        Assert.Equal(["app.ref.txt"], Directory.EnumerateFileSystemEntries(HostGraph).Select(e => Path.GetFileName(e)), StringComparer.Ordinal);
    }

    // A link the read left (to a forged reference list outside, as `x.ref.txt`) or a folder is SY-GRAPH naming the entry; the
    // link is never followed (the forged project reaches no graph), and the host directory is reset and left empty - not even
    // the regular list beside the entry is copied.
    [Theory]
    [InlineData("link", "a symbolic link")]
    [InlineData("folder", "a directory")]
    public async Task ALinkOrAFolderInTheOutput_IsSyGraph_AndNothingIsCopiedOrFollowedAsync(string entry, string kind)
    {
        string forged = Path.Combine(_root, "forged.ref.txt");
        await File.WriteAllTextAsync(forged, "/repo/src/Forged/Forged.csproj\n", Token);
        string plant = entry is "link" ? $"ln -s '{forged}' \"$dir/x.ref.txt\"" : "mkdir \"$dir/x.ref.txt\"";

        AffectedException failure = await Assert.ThrowsAsync<AffectedException>(
            async () => _ = await ReadAsync($"printf '%s\\n' '{App}' > \"$dir/app.ref.txt\"\n{plant}"));

        Assert.True(failure.IsGraphFailure, failure.RuleId);
        Assert.Equal(
            $"the graph read wrote a link or a folder into its output: {Path.Combine(_root, "run", "graph", "x.ref.txt")} is {kind}; the host copies back regular files only (decision 0009, #1369)",
            failure.Message,
            StringComparer.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(HostGraph));
    }
}
