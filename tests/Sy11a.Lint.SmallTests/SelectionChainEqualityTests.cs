using System.Reflection;
using Sy11a.Gate.Affected;
using Sy11a.Gate.FileTree;
using Sy11a.Lint.Check;
using Sy11a.Lint.Cli;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #499: the affected selection written under <c>&lt;base&gt;/artifacts/sy11a-lint/&lt;run-id&gt;</c> walks up through the same
/// Directory.Solution.* / NuGet.config files as a <c>--full</c> build of the same target. The walk is the sandbox's own
/// (<see cref="AncestorBuildFiles"/>), which keeps files under /tmp, so the fixtures sit there. Real directories; Linux only.
/// </summary>
public sealed class SelectionChainEqualityTests : IDisposable
{
    private static readonly string[] _chainNames = ["Directory.Solution.props", "Directory.Solution.targets", "NuGet.config"];

    private static readonly DateTimeOffset _now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine("/tmp", "sy11a-chain-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (!Directory.Exists(_root))
        {
            return;
        }

        Directory.Delete(_root, recursive: true);
    }

    // A solution-kind target (.sln, .slnx, .slnf): the --full build and the selection are both solution builds, so both walk
    // Directory.Solution.* and NuGet.config from the solution's directory (the .slnf's parent solution's directory) upward.
    [Theory]
    [InlineData("repo/All.sln", "repo")]
    [InlineData("repo/All.slnx", "repo")]
    [InlineData("repo/filters/Some.slnf", "repo")]
    public void ChainOfTheSelection_EqualsTheChainOfTheFullTarget_ForASolutionKind(string target, string fullStart)
    {
        RequireLinux();
        string targetPath = Layout(target);
        string fullChain = Chain(Path.Combine(_root, fullStart));

        string baseDirectory = SelectionFile.ResolveBaseDirectory(targetPath);
        Assert.Null(SelectionRunDirectory.FindRefusal(baseDirectory, Path.Combine(_root, "repo")));
        (string runDirectory, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(baseDirectory, Guid.NewGuid().ToString("N"), _now, Path.Combine(_root, "repo"));
        Assert.Null(refusal);
        string selectionChain = Chain(runDirectory);

        Assert.Equal(fullChain, selectionChain);
        Assert.Contains(Path.Combine(_root, "Directory.Solution.props"), selectionChain, StringComparison.Ordinal);
    }

    // A *proj target: a --full build of the project file has no solution, so it imports NO Directory.Solution.* and reads
    // NuGet.config from the project directory upward. The affected side is a .slnx metaproject, which would import
    // Directory.Solution.* from the run directory upward (the next test pins that those imports are switched off); its NuGet.config
    // chain is the project directory upward on both sides.
    [Theory]
    [InlineData("repo/src/App/App.csproj")]
    [InlineData("repo/src/App/App.fsproj")]
    public void ChainOfTheSelection_ForAProjTarget_HasTheFullBuildsNuGetChain_AndTheFullBuildImportsNoSolutionFiles(string target)
    {
        RequireLinux();
        string targetPath = Layout(target);
        string projectDirectory = Path.GetDirectoryName(targetPath)!;

        string baseDirectory = SelectionFile.ResolveBaseDirectory(targetPath);
        Assert.Equal(projectDirectory, baseDirectory);
        Assert.Null(SelectionRunDirectory.FindRefusal(baseDirectory, Path.Combine(_root, "repo")));
        (string runDirectory, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(baseDirectory, Guid.NewGuid().ToString("N"), _now, Path.Combine(_root, "repo"));
        Assert.Null(refusal);

        Assert.Equal(NuGetChain(projectDirectory), NuGetChain(runDirectory));
        Assert.Contains(Path.Combine(projectDirectory, "NuGet.config"), NuGetChain(runDirectory), StringComparison.Ordinal);
        // The full side imports no Directory.Solution.* (a solution-less project build has no solution metaproject). What the
        // .slnx metaproject would import from the run directory without the properties is a non-empty set of files the full build
        // never read; that is why the request must switch the imports off.
        Assert.NotEmpty(SolutionFiles(runDirectory));
    }

    // The affected side's Directory.Solution.* imports are disabled by two build properties. AffectedBuildRequest is private to
    // CheckCommand and BuildRunner has no seam that takes a selection, so the request is read through reflection on that one
    // method (the same way other small tests reach private statics); nothing else is faked: the properties are read off the real
    // BuildRequest it returns.
    [Theory]
    [InlineData("selection.slnx", true)]
    [InlineData("selection.SLNX", true)]
    [InlineData("selection.slnf", false)]
    [InlineData("selection.sln", false)]
    public void AffectedBuildRequest_DisablesTheDirectorySolutionImports_OnlyForASlnxSelection(string selectionName, bool disabled)
    {
        string selectionPath = Path.Combine(_root, selectionName);

        BuildRequest request = AffectedBuildRequest(selectionPath);

        if (!disabled)
        {
            Assert.Null(request.BuildProperties);
            return;
        }

        Assert.NotNull(request.BuildProperties);
        Assert.Equal(2, request.BuildProperties.Count);
        Assert.Equal("false", request.BuildProperties["ImportDirectorySolutionProps"]);
        Assert.Equal("false", request.BuildProperties["ImportDirectorySolutionTargets"]);
        Assert.Equal(selectionPath, request.Target);
        Assert.Equal("abc", request.SelectionHash);
    }

    // SY-LAYOUT: the affected request measures the layout from the resolved graph target, never from the selection file
    // the gate wrote under artifacts/, and carries the direct dependents of the graph it was read from.
    [Fact]
    public void AffectedBuildRequest_CarriesTheLayoutInputsOfTheResolvedGraph_NotOfTheSelection()
    {
        string repo = Path.Combine(_root, "repo");
        string app = repo + "/src/App/App.csproj";
        string lib = repo + "/src/Lib/Lib.csproj";
        ProjectGraph graph = new(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [app] = [lib],
            [lib] = [],
        });

        BuildRequest request = AffectedBuildRequest(Path.Combine(repo, "artifacts", "sy11a-lint", "run", "selection.slnx"), Path.Combine(repo, "All.slnx"), graph);

        Assert.Equal(repo, request.LayoutRoot);
        Assert.NotNull(request.ProjectDependents);
        IReadOnlyDictionary<string, IReadOnlyList<string>> dependents = request.ProjectDependents;
        Assert.Equal([lib], dependents.Keys, StringComparer.Ordinal);
        Assert.Equal([app], dependents[lib], StringComparer.Ordinal);
    }

    [Fact]
    public void AffectedBuildRequestOfAProjectTarget_MeasuresTheLayoutFromTheRepositoryRoot()
    {
        string repo = Path.Combine(_root, "repo");

        BuildRequest request = AffectedBuildRequest(Path.Combine(repo, "artifacts", "sy11a-lint", "run", "selection.slnx"), Path.Combine(repo, "src", "App", "App.csproj"));

        Assert.Equal(repo, request.LayoutRoot);
        Assert.Empty(request.ProjectDependents!);
    }

    [Theory]
    [InlineData("App.csproj")]
    [InlineData("App.fsproj")]
    public void AProjTargetsSelection_IsASlnx_SoItsRequestDisablesTheImports(string project)
    {
        RequireLinux();
        string targetPath = Layout("repo/src/App/" + project);
        (string runDirectory, TreeWriteRefusal? runRefusal) = SelectionRunDirectory.Create(
            SelectionFile.ResolveBaseDirectory(targetPath), Guid.NewGuid().ToString("N"), _now, Path.Combine(_root, "repo"));
        Assert.Null(runRefusal);

        (string selectionPath, TreeWriteRefusal? writeRefusal) = SelectionFile.Write(runDirectory, targetPath, SelectionFile.ParentSolutionOf(targetPath), [], Path.Combine(_root, "repo"));
        Assert.Null(writeRefusal);

        Assert.EndsWith(".slnx", selectionPath, StringComparison.OrdinalIgnoreCase);
        BuildRequest request = AffectedBuildRequest(selectionPath);
        Assert.Equal("false", request.BuildProperties!["ImportDirectorySolutionProps"]);
        Assert.Equal("false", request.BuildProperties["ImportDirectorySolutionTargets"]);
    }

    [Fact]
    public void ChainOfAProjectSelection_IncludesTheProjectLevelNuGetConfig_AndASolutionSelectionDoesNot()
    {
        RequireLinux();
        string project = Layout("repo/src/App/App.csproj");
        string solution = Layout("repo/All.slnx");
        string projectConfig = Path.Combine(_root, "repo", "src", "App", "NuGet.config");

        (string projectRun, TreeWriteRefusal? projectRefusal) = SelectionRunDirectory.Create(
            SelectionFile.ResolveBaseDirectory(project), Guid.NewGuid().ToString("N"), _now, Path.Combine(_root, "repo"));
        (string solutionRun, TreeWriteRefusal? solutionRefusal) = SelectionRunDirectory.Create(
            SelectionFile.ResolveBaseDirectory(solution), Guid.NewGuid().ToString("N"), _now, Path.Combine(_root, "repo"));
        Assert.Null(projectRefusal);
        Assert.Null(solutionRefusal);

        Assert.Contains(projectConfig, Chain(projectRun), StringComparison.Ordinal);
        Assert.DoesNotContain(projectConfig, Chain(solutionRun), StringComparison.Ordinal);
    }

    [Fact]
    public void ChainOfTheOldTempRootSelection_MissesTheRepositoryFiles()
    {
        RequireLinux();
        _ = Layout("repo/All.slnx");
        string temp = Directory.CreateDirectory(Path.Combine(_root, "elsewhere", "run", "slnf")).FullName;

        string chain = Chain(temp);

        Assert.DoesNotContain(Path.Combine(_root, "repo"), chain, StringComparison.Ordinal);
    }

    // The planted-file shape of the issue: files in the OS temp root above a selection. Under the repository the selection no
    // longer walks through that directory.
    [Fact]
    public void FilesPlantedOutsideTheRepository_AreNotInTheSelectionsChain()
    {
        RequireLinux();
        string target = Layout("repo/All.slnx");
        string planted = Directory.CreateDirectory(Path.Combine(_root, "planted")).FullName;
        File.WriteAllText(Path.Combine(planted, "Directory.Solution.props"), "<Project />");
        File.WriteAllText(Path.Combine(planted, "NuGet.config"), "<configuration />");

        (string run, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(
            SelectionFile.ResolveBaseDirectory(target), Guid.NewGuid().ToString("N"), _now, Path.Combine(_root, "repo"));
        Assert.Null(refusal);

        Assert.DoesNotContain(planted, Chain(run), StringComparison.Ordinal);
    }

    // Writes the same chain at the fixture root, in the repository, and (NuGet.config only) in the project directory; returns
    // the full path of the target. The .slnf points at ../All.slnx.
    private string Layout(string target)
    {
        string repo = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        string app = Directory.CreateDirectory(Path.Combine(repo, "src", "App")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(repo, "filters"));
        foreach (string directory in new[] { _root, repo })
        {
            foreach (string name in _chainNames)
            {
                File.WriteAllText(Path.Combine(directory, name), "x");
            }
        }

        File.WriteAllText(Path.Combine(app, "NuGet.config"), "x");
        File.WriteAllText(Path.Combine(repo, "filters", "Some.slnf"), """{ "solution": { "path": "../All.slnx", "projects": [] } }""");
        return Path.Combine(_root, target);
    }

    // The Directory.Solution.* and NuGet.config files the sandbox walk finds from the start directory, in walk order, limited
    // to this fixture (the walk goes on up to / where unrelated machine files could sit).
    private List<string> ChainList(string start)
    {
        return
        [
            .. AncestorBuildFiles.Collect([start]).Where(path =>
                path.StartsWith(_root + "/", StringComparison.Ordinal)
                && _chainNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)),
        ];
    }

    private string Chain(string start) => string.Join('\n', ChainList(start));

    private string NuGetChain(string start) =>
        string.Join('\n', ChainList(start).Where(path => string.Equals(Path.GetFileName(path), "NuGet.config", StringComparison.OrdinalIgnoreCase)));

    // The Directory.Solution.* files a solution (metaproject) build walks up to from the start directory.
    private List<string> SolutionFiles(string start) =>
        [.. ChainList(start).Where(path => Path.GetFileName(path).StartsWith("Directory.Solution.", StringComparison.OrdinalIgnoreCase))];

    // graphTarget and graph are the resolved graph target and the graph the selection was read from (the SY-LAYOUT inputs);
    // by default the repository's solution and an empty graph.
    private BuildRequest AffectedBuildRequest(string selectionPath, string? graphTarget = null, ProjectGraph? graph = null)
    {
        MethodInfo method = typeof(CheckCommand).GetMethod("AffectedBuildRequest", BindingFlags.NonPublic | BindingFlags.Static)!;
        object?[] arguments =
        [
            selectionPath,
            new AffectedSelection(default, [], FullReason: null),
            new ChangeSet("origin/master", "0000000", []),
            graphTarget ?? Path.Combine(_root, "repo", "All.slnx"),
            graph ?? new ProjectGraph(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)),
            Path.Combine(_root, "repo"),
            Path.Combine(_root, "temp"),
            Path.Combine(_root, "targets.props"),
            false,
            _root,
            "dotnet",
            null,
            null,
            "abc",
        ];
        return (BuildRequest)method.Invoke(null, arguments)!;
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The tmpfs mounts and case-sensitive file names are Linux only.");
}
