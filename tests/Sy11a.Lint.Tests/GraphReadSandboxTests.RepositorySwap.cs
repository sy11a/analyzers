using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1404 at the graph read: the load's one restore plan binds the repository writable by its spelling in every read. With
/// the repository at <c>&lt;root&gt;/vt/w/repo</c>, its parent <c>w</c> lies outside every root the plan binds, so code in the
/// first read could swap it for a relative link to <c>$HOME/.config</c> (which holds a <c>repo</c>; bwrap fails on an absolute
/// link, a relative one reaches the target); the recheck before the next read
/// refuses the repository whose real path is no longer its spelling, and the second read never runs. The reads are real
/// (the real dotnet in the real sandbox); a hook before the read target counts each read.
/// </summary>
public sealed partial class GraphReadSandboxTests
{
    private string SwappableRepository => Path.Combine(Root, "vt", "w", "repo");

    private string SwappableReadMarker => Path.Combine(SwappableRepository, "reads.txt");

    [Fact]
    public async Task OnABwrapHost_ARepositoryWhoseParentWasSwappedAfterTheFirstRead_IsTheSecondReadsSandboxFailureAsync()
    {
        using EnvironmentScope scope = await _fixture.SandboxHomeAsync();
        (string app, BuildRequest request) = ArrangeSwappableRepository();
        SandboxedGraphRead read = await SandboxedGraphRead.PrepareAsync(request, Token);
        _ = await read.ReadAsync(app, read.DirectoryFor("first"), Token);
        string parent = Path.GetDirectoryName(SwappableRepository)!;
        Directory.Move(parent, parent + ".moved");
        _ = Directory.CreateSymbolicLink(parent, Path.GetRelativePath(Path.GetDirectoryName(parent)!, Path.Combine(Home, ".config")));

        AffectedException ex = await Assert.ThrowsAsync<AffectedException>(async () => await read.ReadAsync(app, read.DirectoryFor("second"), Token));

        Assert.Equal("SY-SANDBOX", ex.RuleId);
        Assert.False(ex.IsGraphFailure);
        Assert.StartsWith("before the next graph read: ", ex.Message, StringComparison.Ordinal);
        Assert.Contains(
            $"the repository {SwappableRepository} resolves to {Path.Combine(PathHelper.ResolveFinal(Home)!, ".config", "repo")}, not to its own spelling",
            ex.Message,
            StringComparison.Ordinal);
        Assert.Contains("#1404", ex.Message, StringComparison.Ordinal);
        Assert.Equal(["read"], await File.ReadAllLinesAsync(Path.Combine(parent + ".moved", "repo", "reads.txt"), Token));
    }

    // The repository <root>/vt/w/repo with App (no references), the working directory <repo>/sub, the swap target
    // <home>/.config/repo/sub, and a hook before the read target that counts the read.
    private (string App, BuildRequest Request) ArrangeSwappableRepository()
    {
        TestDirectories.Create(Path.Combine(SwappableRepository, ".git"), Path.Combine(SwappableRepository, "sub"), Path.Combine(Home, ".config", "repo", "sub"));
        string app = Path.Combine(SwappableRepository, "App", "App.csproj");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(app)!);
        File.WriteAllText(app, Project);
        File.WriteAllText(Path.Combine(SwappableRepository, "Directory.Build.targets"), $"""
            <Project>
              <Target Name="CountTheRead" BeforeTargets="Sy11aLintListReferences">
                <WriteLinesToFile File="{SwappableReadMarker}" Lines="read" Overwrite="false" />
              </Target>
            </Project>
            """);
        string dotnet = RealPackages.RealDotnet();
        BuildRequest request = BuildRequestBuilder.Full(
            SwappableRepository,
            dotnet,
            new TrustRoots(Packages, Path.GetDirectoryName(dotnet)!, sdkVersion: null, SwappableRepository),
            target: app,
            tempRoot: TempRoot,
            targetsPath: CopyLintTargets(),
            workingDirectory: Path.Combine(SwappableRepository, "sub"));
        return (app, request);
    }
}
