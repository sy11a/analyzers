using System.Globalization;
using System.Text.Json;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// #506: Stryker (through Buildalyzer) reads each project with a design-time build and compiles the Csc source files
// that build lists. The 10-19 nightly `mutate --full` aborted because the design-time build of Sy11a.Lint also built
// five sibling projects, so their Csc sources were attributed to Sy11a.Lint and Stryker failed on a file that is not
// in Sy11a.Lint (MakeTypesInternalSuppressor.cs). These tests run the real design-time build of this repository's
// projects, with the global properties Buildalyzer sets, under the gate's build logger, and read the Csc tasks from
// the evidence record it writes.
// #1369 S4-1b: the full graph read restores in the gate's tool restore sandbox, which rewrites obj/ of every project it
// restores to name the run's packages folder first (the host packages root as the fallback); that folder is deleted with the
// run's decision. So the graph-read row reads a copy of this checkout's tree (CopyOfTheTreeAsync: the tracked files of the
// solution's projects, never the live obj/), and the live checkout's obj/ is left as its own build wrote it (the review's
// minor 3, risk 5.4 of the S4-1 plan). The class holds that copy's one sandbox decision (TestSandboxDecision) and disposes it
// last, so the run folder outlives the row's `--no-restore` design-time builds, which read the copy's obj/. The graph-read
// row skips on a host without a trusted, working bwrap, setpriv, unshare and pasta (RestoreSandboxHost).
[Collection(ConsoleCollection.Name)]
public sealed class DesignTimeBuildTests : IDisposable
{
    private const string CscTaskName = "Csc";

    private const string MetadataFileName = "Sy11a.Lint.AssemblyMetadata.g.cs";

    // The global properties Buildalyzer sets for its design-time build.
    private static readonly string[] _designTimeProperties =
    [
        "-p:DesignTimeBuild=true",
        "-p:SkipCompilerExecution=true",
        "-p:ProvideCommandLineArgs=true",
        "-p:BuildProjectReferences=false",
    ];

    private readonly CacheDirectory _temp = new();

    private TestSandboxDecision? _sandbox;

    public void Dispose()
    {
        _sandbox?.Dispose();
        _temp.Dispose();
    }

    private static string RepositoryRoot { get; } = Sy11a.Lint.Tests.RepositoryRoot.Find();

    private static string LintProject => Path.Combine(RepositoryRoot, "src", "Sy11a.Lint", "Sy11a.Lint.csproj");

    private static string LoggerAssemblyPath
    {
        get
        {
            Assert.True(File.Exists(TestBuild.LoggerAssemblyPath), "the build logger is missing at " + TestBuild.LoggerAssemblyPath);
            return TestBuild.LoggerAssemblyPath;
        }
    }

    // The design-time build of Sy11a.Lint compiles the metadata file the last normal build wrote; a fresh tree has
    // none yet, so the normal build runs once first.
    private static async Task EnsureLintMetadataAsync()
    {
        string metadata = Path.Combine(RepositoryRoot, "src", "Sy11a.Lint", "obj", "Debug", "net11.0", MetadataFileName);
        if (File.Exists(metadata))
        {
            return;
        }

        BuildProcessResult build = await BuildProcess.RunAsync(
            DotnetHost.Resolve(),
            ["build", LintProject, "-nologo", "-noAutoResponse", "-nodeReuse:false"],
            RepositoryRoot,
            environment: null,
            sandbox: null,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(build.ExitCode is 0, build.Output);
        Assert.True(File.Exists(metadata), "the normal build wrote no " + metadata);
    }

    // One design-time build of `project` (no restore, as Buildalyzer runs it) under the build logger. It runs the
    // Compile target into a fresh IntermediateOutputPath of its own: Buildalyzer cleans before its design-time build, so
    // CoreCompile always runs there, and a fresh intermediate folder makes it run here too without cleaning (or
    // writing to) the shared obj folders of this tree. The evidence record is null when the logger wrote none.
    private async Task<(BuildProcessResult Result, BuildEvidence? Evidence, string Intermediate)> DesignTimeBuildAsync(string project, params string[] extraArguments)
    {
        string id = Guid.NewGuid().ToString("N");
        string record = _temp.Combine("evidence-" + id + ".json");
        string intermediate = _temp.Combine("intermediate-" + id) + Path.DirectorySeparatorChar;
        string[] arguments =
        [
            "build",
            project,
            "--no-restore",
            "-nologo",
            "-noAutoResponse",
            "-nodeReuse:false",
            "-t:Compile",
            "-p:IntermediateOutputPath=" + intermediate,
            .. _designTimeProperties,
            .. extraArguments,
            "-logger:Sy11a.Gate.BuildLogger.Sy11aBuildLogger," + LoggerAssemblyPath + ";" + record,
        ];
        BuildProcessResult result = await BuildProcess.RunAsync(
            DotnetHost.Resolve(),
            arguments,
            Path.GetDirectoryName(project)!,
            environment: [new KeyValuePair<string, string>("MSBUILDLOGTASKINPUTS", "1")],
            sandbox: null,
            cancellationToken: TestContext.Current.CancellationToken);
        if (!File.Exists(record))
        {
            return (result, null, intermediate);
        }

        await using FileStream stream = File.OpenRead(record);
        BuildEvidence? evidence = await JsonSerializer.DeserializeAsync<BuildEvidence>(stream, BuildEvidence.SerializerOptions, TestContext.Current.CancellationToken);
        return (result, evidence, intermediate);
    }

    // The problems of one design-time build: every Csc ran in `project` itself (no other project compiled), and every
    // Csc source file exists and lies in the project's directory or in the build's own intermediate folder (the
    // generated files). Returns the problems and the full source paths.
    private static (List<string> Problems, List<string> Sources) InspectCsc(string project, (BuildProcessResult Result, BuildEvidence? Evidence, string Intermediate) build)
    {
        (BuildProcessResult result, BuildEvidence? evidence, string intermediate) = build;
        string name = Path.GetFileName(project);
        string failure = $"{name}: the design-time build failed (exit {result.ExitCode.ToString(CultureInfo.InvariantCulture)}): {OutputTail.Tail(result.Output, 15)}";
        if (evidence is null)
        {
            return ([failure + " (no evidence record)"], []);
        }

        // A failed build still has its record: the Csc checks below name the cause (e.g. a sibling project's Csc)
        // ahead of the build output.
        List<string> problems = [];
        problems.AddRange(evidence.LoggerErrors.Select(e => $"{name}: logger error: {e}"));
        problems.AddRange(evidence.Projects
            .Where(p => p.Tasks.Any(t => IsCsc(t)) && !SamePath(p.ProjectPath, project))
            .Select(p => $"{name}: the design-time build ran Csc in another project, {p.ProjectPath}"));
        problems.AddRange(evidence.OtherConfigurations
            .Where(c => c.Compiled && !SamePath(c.ProjectPath, project))
            .Select(c => $"{name}: the design-time build ran Csc in another project, {c.ProjectPath} ({c.Configuration})"));

        List<BuildEvidenceTask> csc = [.. evidence.Projects.Where(p => SamePath(p.ProjectPath, project)).SelectMany(p => p.Tasks).Where(t => IsCsc(t))];
        if (csc.Count is 0)
        {
            problems.Add($"{name}: the design-time build ran no Csc");
        }

        string projectDirectory = Path.GetDirectoryName(Path.GetFullPath(project)) + Path.DirectorySeparatorChar;
        List<string> sources = [.. csc
            .SelectMany(t => t.Inputs)
            .Where(i => string.Equals(i.Name, "Sources", StringComparison.Ordinal))
            .SelectMany(i => i.Items)
            .Select(item => Path.GetFullPath(Path.Combine(projectDirectory, item.Spec)))
            .Distinct(StringComparer.Ordinal),
        ];
        problems.AddRange(sources.Where(s => !File.Exists(s)).Select(s => $"{name}: Csc source does not exist: {s}"));
        problems.AddRange(sources
            .Where(s => !s.StartsWith(projectDirectory, StringComparison.Ordinal) && !s.StartsWith(intermediate, StringComparison.Ordinal))
            .Select(s => $"{name}: Csc source lies outside the project: {s}"));
        if (result.ExitCode is not 0)
        {
            problems.Add(failure);
        }

        return (problems, sources);
    }

    private static bool IsCsc(BuildEvidenceTask task) => string.Equals(task.TaskName, CscTaskName, StringComparison.Ordinal);

    private static bool SamePath(string left, string right)
        => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.Ordinal);

    // The real graph read of the solution, as `mutate --full` runs it, over a copy of the tree (CopyOfTheTreeAsync) under the
    // class's sandbox decision for that copy: the copy's root, the graph and the folder of the facts files.
    private async Task<(string Tree, ProjectGraph Graph, string GraphDirectory)> ReadFullGraphAsync()
    {
        string tree = await CopyOfTheTreeAsync();
        _sandbox = new TestSandboxDecision(tree);
        string tempRoot = _temp.Combine("tool-temp");
        ProjectGraph? graph = await GraphReadRepository.ReadFullGraphAsync(Path.Combine(tree, "Sy11a.Analyzers.slnx"), tempRoot, tree, _sandbox);
        return (tree, graph!, CommonSteps.GraphDirectoryOf(tempRoot));
    }

    // The copy of this checkout the graph read restores (RepositoryTreeCopy), with the one build output Sy11a.Lint's
    // design-time build compiles: the metadata file its last normal build wrote (EnsureLintMetadataAsync).
    private async Task<string> CopyOfTheTreeAsync()
    {
        string tree = await RepositoryTreeCopy.CreateAsync(RepositoryRoot, _temp.Combine("tree"));
        RepositoryTreeCopy.CopyFile(RepositoryRoot, tree, Path.Combine("src", "Sy11a.Lint", "obj", "Debug", "net11.0", MetadataFileName));
        return tree;
    }

    // The production projects `mutate --full` pairs with a small or medium test project, read the way
    // MutateFullCommand reads them: the full selection, the tier split, and MutateCommand.EnumeratePairs with the
    // production and assembly-reference filters.
    private static List<string> PairedProductionProjects(string tree, ProjectGraph graph, string graphDirectory)
    {
        IReadOnlyList<TestProjectFacts> facts = TestFactsReader.Read(graphDirectory);
        List<ToolProblem> problems = [];
        AffectedTestSelection selected = CommonSteps.SelectAffectedTestProjects(
            facts, new AffectedSelection(AffectedKind.Full, [], FullReason: null), tree, problems);
        Assert.Empty(problems);
        List<TestProject> kept = [.. selected.TestProjects.Where(p => p.Tier.Tier is "small" or "medium")];
        IReadOnlySet<string> productionProjects = MutateTargets.ProductionProjectsOf(MutateTargets.BuildFactsByPath(facts));

        return [
            .. MutateCommand.EnumeratePairs(kept, graph, productionProjects, AsmRefReader.Read(graphDirectory))
                .Select(pair => pair.ProductionPath)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }

    [Fact]
    public async Task LintDesignTimeBuild_RunsOnlyItsOwnCscWithTheMetadataFileAndExistingSourcesAsync()
    {
        await EnsureLintMetadataAsync();

        (List<string> problems, List<string> sources) = InspectCsc(LintProject, await DesignTimeBuildAsync(LintProject));
        Assert.True(problems.Count is 0, string.Join(Environment.NewLine, problems));
        string metadata = Assert.Single(sources, s => string.Equals(Path.GetFileName(s), MetadataFileName, StringComparison.Ordinal));
        Assert.Equal(Path.Combine(RepositoryRoot, "src", "Sy11a.Lint", "obj", "Debug", "net11.0", MetadataFileName), metadata);
        Assert.DoesNotContain(sources, s => string.Equals(Path.GetFileName(s), "MakeTypesInternalSuppressor.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LintDesignTimeBuild_WithoutTheMetadataFile_FailsWithSyManifestAsync()
    {
        // The intermediate output goes to a fresh directory, so the metadata file is missing there; the restore
        // output (project.assets.json) is still read from the project's own obj folder.
        string intermediate = _temp.Combine("obj") + Path.DirectorySeparatorChar;
        string projectExtensions = Path.Combine(RepositoryRoot, "src", "Sy11a.Lint", "obj") + Path.DirectorySeparatorChar;

        (BuildProcessResult result, _, _) = await DesignTimeBuildAsync(
            LintProject,
            "-p:BaseIntermediateOutputPath=" + intermediate,
            "-p:MSBuildProjectExtensionsPath=" + projectExtensions);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("SY-MANIFEST", result.Output, StringComparison.Ordinal);
        Assert.Contains("run a normal build first", result.Output, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_temp.Path, "obj"), result.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(intermediate, "Debug", "net11.0", MetadataFileName)));
    }

    // The issue's pin: mutate's sandbox can set up every project `mutate --full` would pair. This runs one real
    // design-time build per paired production project.
    [Fact]
    public async Task MutateFullProductionProjects_DesignTimeBuildsListOnlyTheirOwnExistingSourcesAsync()
    {
        await EnsureLintMetadataAsync();
        (string tree, ProjectGraph graph, string graphDirectory) = await ReadFullGraphAsync();
        List<string> projects = PairedProductionProjects(tree, graph, graphDirectory);
        Assert.NotEmpty(projects);

        // Each build has its own evidence record and intermediate folder and reads the shared obj folders only, so they overlap.
        List<string>[] perProject = new List<string>[projects.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, projects.Count),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = TestContext.Current.CancellationToken },
            async (index, _) => perProject[index] = InspectCsc(projects[index], await DesignTimeBuildAsync(projects[index])).Problems);
        List<string> problems = [.. perProject.SelectMany(list => list)];

        Assert.True(
            problems.Count is 0,
            "paired projects: " + string.Join(", ", projects.Select(p => Path.GetFileName(p))) + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }
}
