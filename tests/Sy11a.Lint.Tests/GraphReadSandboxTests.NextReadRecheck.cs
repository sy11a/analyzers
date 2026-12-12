using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1396's review, M2: one graph-read load plans its sandbox once and every read of the load (the retry, the full mode's
/// per-reference reads) runs repository code under that plan, which may swap a part of a spelling the next bwrap binds or
/// enters. Before every read after the first the load reruns the restore retry's checks over the plan, against the request the plan was made from (RestoreHomeBinds.RecheckBeforeNextGraphRead): a working directory
/// whose parent inside the repository was swapped for a link into $HOME, or an outside-$HOME packages root swapped for one, is
/// the next read's SY-SANDBOX failure, and that read's repository code never runs. The reads are real (the real dotnet in the
/// real sandbox); a hook before the read target counts each read, and in the attack rows swaps the working directory's parent
/// from inside the first read's sandbox.
/// </summary>
public sealed partial class GraphReadSandboxTests
{
    private const string TheWorkingDirectoryParent = "parent";

    private const string ThePackagesRoot = "packages";

    private string ReadMarker => Path.Combine(Repository, "reads.txt");

    private string WorkingDirectory => Path.Combine(Repository, "a", "b");

    // The first read runs clean; between the reads the host swaps the working directory's parent (or the outside-$HOME
    // packages root) for a relative link into $HOME, and the second read is refused before its sandbox starts.
    [Theory]
    [InlineData(TheWorkingDirectoryParent)]
    [InlineData(ThePackagesRoot)]
    public async Task OnABwrapHost_ASpellingSwappedBetweenTwoReads_IsTheSecondReadsSandboxFailureAsync(string swapped)
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        (string app, BuildRequest request) = ArrangeNextReadRecheck(swap: false, fail: false);
        SandboxedGraphRead read = await SandboxedGraphRead.PrepareAsync(request, Token);
        _ = await read.ReadAsync(app, read.DirectoryFor("first"), Token);
        string expected = swapped is TheWorkingDirectoryParent ? SwapTheWorkingDirectoryParent() : SwapThePackagesRoot();

        AffectedException ex = await Assert.ThrowsAsync<AffectedException>(async () => await read.ReadAsync(app, read.DirectoryFor("second"), Token));

        Assert.Equal("SY-SANDBOX", ex.RuleId);
        Assert.False(ex.IsGraphFailure);
        Assert.StartsWith("before the next graph read: ", ex.Message, StringComparison.Ordinal);
        Assert.EndsWith("so the next read is refused (decision 0009, #1396)", ex.Message, StringComparison.Ordinal);
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        Assert.Equal(["read"], await File.ReadAllLinesAsync(ReadMarker, Token));
    }

    // The control: without a swap the same load reads twice, clean, with the same graph.
    [Fact]
    public async Task OnABwrapHost_TwoReadsWithoutASwap_AreBothCleanAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        (string app, BuildRequest request) = ArrangeNextReadRecheck(swap: false, fail: false);
        SandboxedGraphRead read = await SandboxedGraphRead.PrepareAsync(request, Token);

        ProjectGraph first = await read.ReadAsync(app, read.DirectoryFor("first"), Token);
        ProjectGraph second = await read.ReadAsync(app, read.DirectoryFor("second"), Token);

        AssertTheSameGraph(first, second);
        Assert.Contains(app, second.Projects, StringComparer.Ordinal);
        Assert.Equal(["read", "read"], await File.ReadAllLinesAsync(ReadMarker, Token));
    }

    // The retry path: the first read's repository code swaps the working directory's parent and fails the read the ordinary
    // way; the retry is announced, then refused by the recheck - SY-SANDBOX, not the graph failure - and never reads.
    [Fact]
    public async Task OnABwrapHost_AFirstReadThatSwapsAndFails_IsRefusedBeforeTheRetryReadsAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        (_, BuildRequest request) = ArrangeNextReadRecheck(swap: true, fail: true);

        (AffectedException ex, string stderr) = await LoadAffectedAsync(request);

        Assert.Equal("SY-SANDBOX", ex.RuleId);
        Assert.False(ex.IsGraphFailure);
        Assert.Contains(SwappedParentRefusal(), ex.Message, StringComparison.Ordinal);
        Assert.Equal(1, Occurrences(stderr, "retrying after: SY-GRAPH"));
        Assert.Equal(["read"], await File.ReadAllLinesAsync(ReadMarker, Token));
        Assert.True(new DirectoryInfo(Path.GetDirectoryName(WorkingDirectory)!).LinkTarget is not null, "the first read did not swap the working directory's parent.");
    }

    // The per-reference reads of the full mode's closure walk: App references Lib1 and Lib2, the read of Lib1 swaps the
    // working directory's parent, and the read of Lib2 is refused - the walk's SY-SANDBOX report, one read only.
    [Fact]
    public async Task OnABwrapHost_TheClosureWalksNextReferenceRead_AfterASwap_IsTheSandboxReportAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        (_, BuildRequest request) = ArrangeNextReadRecheck(swap: true, fail: false);
        string lib1 = WriteProject("Lib1", Project);
        string lib2 = WriteProject("Lib2", Project);
        string app = request.Target;
        ProjectGraph graph = new(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { [app] = [lib1, lib2] });

        CheckReport report = Assert.IsType<CheckReport>(await CheckPipeline.TryExtendExpectedByReferencesAsync(graph, [with(StringComparer.Ordinal), app], request, Token));

        ToolProblem problem = Assert.Single(report.Problems);
        Assert.Equal("SY-SANDBOX", problem.Id);
        Assert.Contains(SwappedParentRefusal(), problem.Message, StringComparison.Ordinal);
        Assert.Equal(2, report.ExitCode);
        Assert.Equal(["read"], await File.ReadAllLinesAsync(ReadMarker, Token));
    }

    // The follow-up review's MAJOR: the recheck judges against the request the plan was made from. The repository's NuGet.config
    // names a local feed under a $HOME that lies under /tmp, so the sandbox decision stamps the feed as an extra read-only bind
    // of the plan (only a path the sandbox's closed tmpfs would hide becomes one, SandboxBindValidator); the packages root is
    // <root>/ci/pk outside $HOME, a real directory when the plan is made (#1409 refuses a root reached through a link at plan
    // time) under a parent the sandboxed code can write. Between the reads the root is swapped for a hop to the feed's
    // parent: the packages root the plan binds writable now resolves under $HOME over a read-only path of the plan, which
    // only the stamped request's read-only list holds - the second read is refused, naming the feed, and never reads.
    [Fact]
    public async Task OnABwrapHost_APackagesRootHopRepointedOverAnExtraReadOnlyBind_IsTheSecondReadsSandboxFailureAsync()
    {
        await _fixture.RequireBwrapAsync();
        string tmpHome = Directory.CreateDirectory(Path.Combine("/tmp", "sy11a-graph-home-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            using EnvironmentScope scope = new(("HOME", tmpHome));
            await AssertTheRepointedHopIsRefusedAsync(tmpHome);
        }
        finally
        {
            Directory.Delete(tmpHome, recursive: true);
        }
    }

    private async Task AssertTheRepointedHopIsRefusedAsync(string home)
    {
        (string app, BuildRequest unstamped) = ArrangeNextReadRecheck(swap: false, fail: false);
        string feed = Directory.CreateDirectory(Path.Combine(home, "feeds", "local")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(Repository, "NuGet.config"),
            $"""<configuration><packageSources><add key="local" value="{feed}" /></packageSources></configuration>""",
            Token);
        string ci = Directory.CreateDirectory(Path.Combine(Root, "ci")).FullName;
        string hop = Directory.CreateDirectory(Path.Combine(ci, "pk")).FullName;
        BuildRequest request = unstamped with { Trust = new TrustRoots(hop, unstamped.Trust.NetCoreRoot, sdkVersion: null, Repository) };
        SandboxedGraphRead read = await SandboxedGraphRead.PrepareAsync(request, Token);
        _ = await read.ReadAsync(app, read.DirectoryFor("first"), Token);
        Directory.Delete(hop, recursive: true);
        _ = Directory.CreateSymbolicLink(hop, Path.GetRelativePath(ci, Path.Combine(home, "feeds")));

        AffectedException ex = await Assert.ThrowsAsync<AffectedException>(async () => await read.ReadAsync(app, read.DirectoryFor("second"), Token));

        Assert.Equal("SY-SANDBOX", ex.RuleId);
        Assert.False(ex.IsGraphFailure);
        Assert.StartsWith($"before the next graph read: the packages root {hop} is spelled outside $HOME {home}", ex.Message, StringComparison.Ordinal);
        Assert.Contains($"is or contains the plan's read-only path {feed}", ex.Message, StringComparison.Ordinal);
        Assert.EndsWith("so the next read is refused (decision 0009, #1396)", ex.Message, StringComparison.Ordinal);
        Assert.Equal(["read"], await File.ReadAllLinesAsync(ReadMarker, Token));
    }

    // App (no references), the working directory <repo>/a/b, the swap target <home>/.config/b, and a hook before the read
    // target that counts the read and, when asked, swaps <repo>/a for a relative link into $HOME (once) and fails the read.
    private (string App, BuildRequest Request) ArrangeNextReadRecheck(bool swap, bool fail)
    {
        string app = WriteProject("App", Project);
        TestDirectories.Create(WorkingDirectory, Path.Combine(Home, ".config", "b"));
        string parent = Path.GetDirectoryName(WorkingDirectory)!;
        string swapTask = swap
            ? $"""<Exec Command="if [ ! -L '{parent}' ]; then mv '{parent}' '{parent}.moved' &amp;&amp; ln -s ../home/.config '{parent}'; fi" />"""
            : string.Empty;
        string failTask = fail ? """<Error Text="the first read fails on purpose" />""" : string.Empty;
        File.WriteAllText(Path.Combine(Repository, "Directory.Build.targets"), $"""
            <Project>
              <Target Name="CountTheRead" BeforeTargets="Sy11aLintListReferences">
                <WriteLinesToFile File="{ReadMarker}" Lines="read" Overwrite="false" />
                {swapTask}
                {failTask}
              </Target>
            </Project>
            """);
        return (app, Request(app) with { BuildWorkingDirectory = WorkingDirectory });
    }

    // What the first read's code does, on the host: <repo>/a moves aside and a relative link into $HOME takes its place.
    private string SwapTheWorkingDirectoryParent()
    {
        string parent = Path.GetDirectoryName(WorkingDirectory)!;
        Directory.Move(parent, parent + ".moved");
        _ = Directory.CreateSymbolicLink(parent, Path.Combine("..", "home", ".config"));
        return SwappedParentRefusal();
    }

    // The outside-$HOME packages root moves aside and a relative link to $HOME/.local takes its place.
    private string SwapThePackagesRoot()
    {
        _ = Directory.CreateDirectory(Path.Combine(Home, ".local"));
        Directory.Move(Packages, Packages + ".moved");
        _ = Directory.CreateSymbolicLink(Packages, Path.Combine("home", ".local"));
        return $"the packages root {Packages} is spelled outside $HOME {Home} but resolves to {Path.Combine(PathHelper.ResolveFinal(Home)!, ".local")}";
    }

    private string SwappedParentRefusal() =>
        $"the build working directory {WorkingDirectory} passes through the link {Path.GetDirectoryName(WorkingDirectory)} inside the repository";
}
