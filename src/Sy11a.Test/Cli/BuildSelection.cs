using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Xml;
using System.Xml.Linq;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// Builds the selection: one `dotnet build` of the entry target, or one build per
// affected `Projects`-mode selected test project, then reads the build logger's
// record after each successful build (plan 0002 M3, T25b, R-081 / R-082). The
// record path is `<tempRoot>/build/evidence-NNN.json` (3-digit, 1-based, in
// build order); the directory is created first. Each accepted record feeds the
// Csc evidence index; a record the reader rejects is reported as SY-BUILDLOG
// and the run fails closed before any test runs (operator decision 2026-10-12,
// the same fail-closed as the Playwright preflight). A failed build is not
// read — the SY-BUILD path stays as it was.
internal static class BuildSelection
{
    // The file kinds a build reads from a project's own tree: its sources -
    // the hand-written ones and the generated-source inputs (.razor,
    // .cshtml, .xaml, .tt: a file the build compiles or transforms) - its
    // project file and the props/targets that live next to it. A file of any
    // other kind (a readme, a data file the build does not read) is not an
    // input, so it cannot make an assembly stale.
    private static readonly string[] _inputExtensions =
        [".cs", ".csproj", ".props", ".targets", ".resx", ".razor", ".cshtml", ".xaml", ".tt"];

    // The files MSBuild imports for every project without being told to: the
    // nearest Directory.Build.props / Directory.Build.targets above the project
    // and the Directory.Packages.props of the central package management.
    // `global.json` is not an import but an input of the same kind (the SDK
    // resolver reads it and it pins the SDK the build uses), and it is read
    // separately: it is JSON, not a project file, and the walk never parses
    // it - only its write time is compared.
    private static readonly string[] _implicitImports =
        ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];

    // The walk of a project's own tree stops here: a symlink loop must not
    // turn the staleness check into an endless walk.
    private const int MaxDirectoryDepth = 32;

    // The comparer of the visited sets of the walk: the canonical paths of
    // two spellings of the same file must be one entry, or a cycle of
    // references (A -> B -> A) never ends. A path is case-insensitive on
    // Windows and case-sensitive on Linux.
    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static async Task<BuildSelectionResult> RunAsync(
        string buildEntryTarget,
        List<string>? perProjectBuildTargets,
        string tempRoot,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        string repositoryRoot,
        CancellationToken cancellationToken,
        ForcedCscSet? forcedCsc = null)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        List<BuildEvidence> records = [];
        List<ToolProblem> evidenceProblems = [];
        _ = Directory.CreateDirectory(BuildEvidenceDirectoryOf(tempRoot));

        // #1368 C8: the build is the `build` phase (a stderr line only).
        // #1369 S4-2b: a step the build sandbox refused stops the steps;
        // the refusal is the result's SandboxRefusal (SYT-PREFLIGHT).
        TestBuildOutcome? stopped = await PhaseTiming.TimeAsync(
            "build",
            async () => await BuildOnceAsync(
                buildEntryTarget, perProjectBuildTargets, forcedCsc, tempRoot, records, evidenceProblems,
                buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

        stopwatch.Stop();
        BuildResult? failed = stopped?.Result;
        string? refusal = stopped?.SandboxRefusal;
        bool accepted = stopped is null && evidenceProblems.Count is 0;
        CscEvidenceIndex index = accepted ? CscEvidenceIndex.Build(records) : CscEvidenceIndex.Empty;
        if (accepted && forcedCsc is not null)
        {
            // Fail closed (#1184): a forced project with no Csc record is an evidence problem.
            evidenceProblems.AddRange(forcedCsc.MissingEvidence(index, repositoryRoot));
            if (evidenceProblems.Count > 0)
            {
                index = CscEvidenceIndex.Empty;
            }
        }

        IReadOnlyList<RunOtherConfiguration>? otherConfigurations =
            records.Count > 0 ? RunOtherConfiguration.From(records, repositoryRoot) : null;

        return new BuildSelectionResult(
            RoundSeconds(stopwatch.Elapsed.TotalSeconds), failed, evidenceProblems, index, otherConfigurations, refusal);
    }

    // The `--no-build` path of the build step (#1079): no build runs, and
    // the tool reads what the earlier build left — the built test assembly
    // of every selected test project, at the path the build would have
    // written it. A project whose assembly is missing is a SYT-RUN
    // problem that names what to rebuild: the run fails closed, it never
    // builds again behind the caller's back. The compiler inputs are not
    // on disk either (only a build through this tool records them), so the
    // evidence index is empty and the rules that read it fail closed on
    // their own.
    //
    // An assembly that is on disk but older than the inputs it was built
    // from is refused the same way (#1079 MAJOR-2): a stale assembly runs
    // green and reports nothing, which is worse than a missing one. The
    // comparison is against the newest input of the project and of every
    // project it references (its sources, its project file, the props and
    // targets it imports, and the inputs of the referenced projects).
    // Each referenced project's own OUTPUT dll is compared the same way
    // against its own inputs (#1079): a test dll newer than every input
    // can still load a stale referenced dll, which the input comparison
    // alone never sees.
    //
    // The walk this method drives normalizes every path it follows
    // (#1079): a project file, an imported file and a project reference all
    // go through Path.GetFullPath, and a `\` is a separator on every
    // platform (a Windows-authored path resolves the same way here as it
    // does on Windows - otherwise the reference drops out of the walk and
    // its stale dll runs green). The canonical paths are what the visited
    // sets hold, so a cycle of references ends instead of looping forever.
    // A reference or an import that cannot be resolved fails the run
    // closed: an edge the walk cannot follow is an input the walk cannot
    // compare.
    //
    // Every input the walk cannot read fails the run closed as well
    // (#1079 minor): a missing or unreadable input is named in the
    // refusal. A walk that skips it would compare less than it thinks it
    // compares, and the assembly it lets through is stale.
    //
    // The edges the walk skips without failing the run (a referenced
    // project with no dll under bin matching its file name, a tree the
    // depth cap stops, references declared only in imported files) are
    // collected during the walk; when any were skipped, ONE report-only
    // advisory line names them (#1079). The advisory rides `advisories`
    // (the report's "Advisory (not gated)" list); it is never a problem
    // and never fails the gate.
    //
    // A test assembly whose entry point xunit.v3 generated as the dual
    // host is refused here as well (#1533): built without
    // UseMicrosoftTestingPlatformRunner=true, its Main dispatches to
    // xunit's native in-proc runner unless the arguments carry a
    // dotnet-test server flag, and the runner that branch starts parses
    // the run's shared MTP tail with xunit's own parser, which rejects
    // the first MTP option (exit 3, "error: unknown option:
    // --results-directory") before MTP or any test runs. The tool's own
    // build forces the property (TestBuild.BuildArguments), so under
    // --no-build only a binary the caller built reaches this walk; the
    // refusal names the property that produces the entry point the run
    // needs, the same one this repository's own test projects set for
    // #1181. The dual template is recognized by its dispatch literal
    // "--internal-msbuild-node": the MTP-only entry point dispatches on
    // "-automated"/"@@" instead and never carries it. .NET string
    // literals live in the assembly's UTF-16 user-string heap, so the
    // search is a byte search for the UTF-16 encoding. A target the walk
    // cannot read is left to the run, where the mapper's exit-3
    // argument-abort contract (TestRunOutcomeMapper.IsArgumentAbort,
    // #1181) still fails it closed.
    public static BuildSelectionResult Reuse(
        IReadOnlyList<TestProject> testProjects,
        string repositoryRoot,
        List<AdvisorySignal>? advisories = null)
    {
        ArgumentNullException.ThrowIfNull(testProjects);

        WalkContext context = new(repositoryRoot);
        HashSet<string> checkedReferences = [with(PathComparer)];
        foreach (TestProject project in testProjects)
        {
            if (!File.Exists(project.TargetPath))
            {
                string relative = PathHelper.ToRepoRelative(project.TargetPath, repositoryRoot);
                context.Problems.Add(new ToolProblem(
                    "SYT-RUN",
                    $"the tree is not built at this SHA: {relative} is missing; rebuild it (run the check without --no-build) before using --no-build"));
                continue;
            }

            if (DispatchesToNativeRunner(project.TargetPath))
            {
                context.Problems.Add(new ToolProblem(
                    "SYT-RUN",
                    $"the test assembly of {project.Name} does not start on MTP when run directly: it was built without UseMicrosoftTestingPlatformRunner=true, so its entry point dispatches to xunit's native runner, which rejects the run's MTP arguments (exit 3, unknown option); rebuild it with -p:UseMicrosoftTestingPlatformRunner=true (the property this tool's own build passes) before running with --no-build"));
            }

            Staleness staleness = StalenessOf(project, repositoryRoot, context);
            if (staleness.Cause is not StalenessCause.None)
            {
                context.Problems.Add(new ToolProblem(
                    "SYT-RUN",
                    StaleMessage($"test assembly of {project.Name}", project.RepoRelativePath, staleness, repositoryRoot)));
            }

            CheckReferencedAssemblies(project, repositoryRoot, checkedReferences, context);
        }

        if (context.SkippedEdges.Count > 0)
        {
            advisories?.Add(SkippedEdgesAdvisory(context.SkippedEdges));
        }

        return new BuildSelectionResult(
            Seconds: 0, FailedBuild: null, EvidenceProblems: context.Problems, Evidence: CscEvidenceIndex.Empty, OtherConfigurations: null);
    }

    // The UTF-16 encoding of the dual entry point's dispatch literal, the one string the
    // MTP-only entry point never carries.
    private static readonly byte[] _nativeRunnerDispatchLiteral =
        [.. System.Text.Encoding.Unicode.GetBytes("--internal-msbuild-node")];

    // True when the built test assembly carries xunit.v3's dual entry point (#1533). An
    // assembly the walk cannot read counts as not detected: the run's own exit-3 mapping
    // is the fail-closed backstop for every host shape this scan does not recognize.
    private static bool DispatchesToNativeRunner(string targetPath)
    {
        try
        {
            return File.ReadAllBytes(targetPath).AsSpan().IndexOf(_nativeRunnerDispatchLiteral) >= 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // The one advisory line for the edges the walk skipped: report only,
    // never a problem (it rides the report's "Advisory (not gated)" list
    // and never fails the gate). The line names the count and the distinct
    // skipped edges, sorted ordinally for a deterministic report (#1079).
    // The tail says what the edges cost: the assemblies behind them were
    // not compared for staleness by this run.
    private static AdvisorySignal SkippedEdgesAdvisory(IReadOnlyCollection<string> skippedEdges)
    {
        List<string> edges = [.. skippedEdges];
        edges.Sort(StringComparer.Ordinal);
        string count = edges.Count is 1 ? "1 comparison edge" : $"{edges.Count} comparison edges";
        string tail = edges.Count is 1
            ? "the assembly behind it was not compared for staleness"
            : "the assemblies behind them were not compared for staleness";
        return new AdvisorySignal(
            Kind: "SYT-RUN-ADVISORY",
            Path: null,
            Line: 0,
            Message: $"the staleness walk of --no-build skipped {count} (report only): {string.Join("; ", edges)}; {tail}",
            Detail: null);
    }

    // The build steps in order. The whole-solution target (full mode, or an affected
    // run whose selection is Full) is one --no-incremental step, as it always was, and
    // so are the per-project targets of an affected run without a forced-Csc set.
    // With a forced-Csc set (#1184) the tree is built ONCE, incrementally, through the
    // entry target - one invocation instead of one per selected test project, because
    // every invocation with the build logger re-reads the closure of its project
    // (measured 15-35 s each) and the selected projects share most of it - and the
    // set's projects follow as one targeted rebuild each (see ForcedCscSet).
    private static List<(string Target, BuildKind Kind)> StepsOf(
        string buildEntryTarget,
        List<string>? perProjectBuildTargets,
        ForcedCscSet? forcedCsc)
    {
        if (perProjectBuildTargets is null)
        {
            return [(buildEntryTarget, BuildKind.Evidence)];
        }

        if (forcedCsc is null)
        {
            return [.. perProjectBuildTargets.Select(t => (t, BuildKind.Evidence))];
        }

        List<(string Target, BuildKind Kind)> steps = [(buildEntryTarget, BuildKind.Incremental)];
        steps.AddRange(forcedCsc.Projects.Select(p => (p, BuildKind.ForcedRebuild)));
        return steps;
    }

    // The steps in order: null when every step built (or a record was
    // rejected, which `evidenceProblems` carries), else the step that
    // stopped them - a failed build or a refusal of the build sandbox.
    private static async Task<TestBuildOutcome?> BuildOnceAsync(
        string buildEntryTarget,
        List<string>? perProjectBuildTargets,
        ForcedCscSet? forcedCsc,
        string tempRoot,
        List<BuildEvidence> records,
        List<ToolProblem> evidenceProblems,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        CancellationToken cancellationToken)
    {
        int n = 1;
        foreach ((string buildTarget, BuildKind kind) in StepsOf(buildEntryTarget, perProjectBuildTargets, forcedCsc))
        {
            TestBuildOutcome? stopped = await RunBuildAndReadEvidenceAsync(
                buildTarget, kind, n, tempRoot, records, evidenceProblems,
                buildWorkingDirectory, sandbox, dotnetPath, cancellationToken).ConfigureAwait(false);
            if (stopped is not null)
            {
                return stopped;
            }

            if (evidenceProblems.Count > 0)
            {
                return null;
            }

            n++;
        }

        return null;
    }

    // One step and its record: null when the build passed (its record read
    // into `records` or rejected into `evidenceProblems`), else the outcome
    // that stops the steps (a failed build, a sandbox refusal).
    private static async Task<TestBuildOutcome?> RunBuildAndReadEvidenceAsync(
        string target,
        BuildKind kind,
        int buildNumber,
        string tempRoot,
        List<BuildEvidence> records,
        List<ToolProblem> evidenceProblems,
        string buildWorkingDirectory,
        TestSandboxDecision sandbox,
        string dotnetPath,
        CancellationToken cancellationToken)
    {
        string recordPath = RecordPathOf(tempRoot, buildNumber);
        TestBuildOutcome outcome = await TestBuild.BuildAsync(target, recordPath, buildWorkingDirectory, sandbox, dotnetPath, kind, cancellationToken).ConfigureAwait(false);
        if (outcome.Result is not { ExitCode: 0 })
        {
            return outcome;
        }

        AccumulateIfReadable(recordPath, evidenceProblems, records);
        return null;
    }

    private static void AccumulateIfReadable(
        string recordPath,
        List<ToolProblem> evidenceProblems,
        List<BuildEvidence> records)
    {
        BuildEvidence? evidence = BuildEvidenceReader.Read(recordPath, evidenceProblems);
        if (evidence is null)
        {
            return;
        }

        records.Add(evidence);
    }

    // The staleness of the assembly on disk against the newest input of the
    // project or of one of the projects it references. An input the walk
    // cannot read or find is refused through the context (#1079 minor), and
    // a refused input answers DateTime.MinValue: the run fails closed on
    // the refusal, whatever this comparison answers.
    private static Staleness StalenessOf(TestProject project, string repositoryRoot, WalkContext context)
    {
        DateTime assemblyTime = WriteTimeOf(project.TargetPath, context);
        if (assemblyTime == DateTime.MinValue)
        {
            return Staleness.None;
        }

        return StalenessOf(NewestInputTime(project, repositoryRoot, context), assemblyTime);
    }

    // The staleness of one assembly against the signals of a walk: a build
    // input newer than the assembly is the exact signal (the assembly is
    // built from that input); only a folder's own write time newer is the
    // deletion signal, and it names the folder whose time is the newest
    // (#1079).
    private static Staleness StalenessOf(InputTimes inputs, DateTime assemblyTime)
    {
        if (inputs.Files > assemblyTime)
        {
            return new Staleness(Cause: StalenessCause.Input, FolderPath: null);
        }

        return inputs.Folders > assemblyTime
            ? new Staleness(Cause: StalenessCause.Folder, FolderPath: inputs.FolderPath)
            : Staleness.None;
    }

    // The refusal of a stale assembly (#1079). The exact signal (a build
    // input is newer than the assembly) keeps the plain rebuild advice: a
    // rebuild rewrites the output. The folder signal (only a folder's own
    // write time is newer) names its cause and the remedy that clears it:
    // a folder time changes for reasons no build input explains (a fixture,
    // a swap file, a test-results folder, a checkout), so the assembly may
    // still be current, and only a rebuild that rewrites the outputs (one
    // with --no-incremental) moves the assembly past it - an incremental
    // rebuild does not clear it.
    private static string StaleMessage(string subject, string tail, Staleness staleness, string repositoryRoot)
    {
        if (staleness.Cause is StalenessCause.Folder)
        {
            string folder = PathHelper.ToRepoRelative(staleness.FolderPath ?? string.Empty, repositoryRoot);
            return $"the {subject} is older than its inputs; the only newer signal is the write time of the folder {folder}, which changes for reasons no build input explains (an entry was added to or removed from it), so the assembly may still be current; rebuild with --no-incremental before running with --no-build, because an incremental rebuild does not rewrite the outputs ({tail})";
        }

        return $"the {subject} is older than its inputs; rebuild before running with --no-build ({tail})";
    }

    // The queue that opens a closure walk: the project itself, declared by
    // itself, and the canonical root its references are resolved against
    // (null when the project file has no canonical form).
    private static Queue<WalkedProject> SeedWalk(TestProject project, out string? root)
    {
        Queue<WalkedProject> queue = new();
        queue.Enqueue(new WalkedProject(project.ProjectPath, project.ProjectPath));
        root = TryGetFullPath(project.ProjectPath);
        return queue;
    }

    // The next project of a closure walk that is not visited yet: dequeues
    // from `queue` until one whose path canonicalizes and is new to `visited`
    // (a path that cannot be canonicalized has no inputs to compare, a
    // visited project was already compared - both are skipped). False when
    // the walk is done; true with the dequeued project and its canonical
    // path otherwise.
    private static bool TryNextUnvisited(
        Queue<WalkedProject> queue,
        HashSet<string> visited,
        out WalkedProject walked,
        [NotNullWhen(true)] out string? canonical)
    {
        walked = default;
        while (queue.Count > 0)
        {
            walked = queue.Dequeue();
            canonical = TryGetFullPath(walked.Path);
            if (canonical is not null && visited.Add(canonical))
            {
                return true;
            }
        }

        canonical = null;
        return false;
    }

    // The newest write time among the inputs of a project and of every project
    // it references (directly or through another project): the files of the
    // project's own tree (its sources, its project file), the props and
    // targets it imports, and the inputs of the referenced projects. The two
    // signals are kept apart (#1079): the files are the exact signal, the
    // folder times are the deletion signal.
    // DateTime.MinValue in both when no input is on disk.
    //
    // Every path of the walk is canonical (#1079): the project file, the
    // imported files and the project references go through Path.GetFullPath,
    // so two spellings of one file are one file and the visited set (of
    // the canonical paths) ends a cycle of references instead of looping
    // forever. A reference or an import that cannot be resolved fails the
    // walk closed: the edge would be skipped, and an edge that is skipped is
    // an input that is never compared - a stale dll that runs green.
    // References declared only in imported props/targets files are not read:
    // closing that would mean re-evaluating the import graph the way MSBuild
    // does, so the edge is skipped - a fail-open edge of this heuristic.
    //
    // The project file of the walked project itself is an input too, and it
    // is read like every other one: a project file that is missing or
    // cannot be read fails the walk closed (#1079) - the walk cannot
    // compare the assembly against the inputs of a project whose file it
    // cannot read, and a skipped file is an input that is never compared.
    private static InputTimes NewestInputTime(TestProject project, string repositoryRoot, WalkContext context)
    {
        InputTimes newest = InputTimes.None;
        HashSet<string> visited = [with(PathComparer)];
        Queue<WalkedProject> queue = SeedWalk(project, out string? root);

        while (TryNextUnvisited(queue, visited, out WalkedProject walked, out string? canonical))
        {
            string? directory = TryGetDirectory(canonical);
            if (directory is null)
            {
                continue;
            }

            // The project file is read before its tree is walked: a project
            // file the walk cannot read fails the walk closed, and the tree
            // of a project whose file is unreadable is walked for nothing.
            if (!TryReadProjectFile(canonical, root, walked, project, context, out XDocument? document))
            {
                continue;
            }

            newest = newest.Merge(InputTimes.FileTime(WriteTimeOf(canonical, context)));
            newest = newest.Merge(NewestProjectFileTime(directory, context));
            newest = newest.Merge(InputTimes.FileTime(NewestImplicitImportTime(directory, repositoryRoot, visited, canonical, context)));
            newest = newest.Merge(InputTimes.FileTime(GlobalJsonTime(repositoryRoot, context)));
            newest = newest.Merge(InputTimes.FileTime(NewestExplicitImportTime(document!, directory, directory, visited, canonical, context)));
            foreach (string reference in ProjectReferencesOf(document!, directory, canonical, context))
            {
                queue.Enqueue(new WalkedProject(reference, canonical));
            }
        }

        return newest;
    }

    // The project file of the walk, read as XML. A file the walk cannot read
    // fails the walk closed and the message names it: the walk cannot
    // compare the assembly against the inputs of a project whose file it
    // cannot read (#1079). False when the file could not be read.
    private static bool TryReadProjectFile(
        string canonical,
        string? root,
        WalkedProject walked,
        TestProject project,
        WalkContext context,
        out XDocument? document)
    {
        FileRead read = ReadXmlFile(canonical, out document);
        if (read is FileRead.Ok)
        {
            return true;
        }

        if (string.Equals(canonical, root, StringComparison.Ordinal))
        {
            // The walk's own root: the project file of the test project is
            // missing or cannot be read.
            context.ReportUnreadableProjectFile(canonical, ReasonOf(read), project.Name);
            return false;
        }

        // A referenced project file the walk cannot read: the reference to
        // it cannot be resolved, the walk fails closed.
        context.ReportUnresolved("reference", "referenced by", canonical, ReasonOf(read), walked.DeclaredBy);
        return false;
    }

    // Each referenced project's output dll vs its own inputs (#1079): walks
    // the ProjectReference closure of `project` (directly and through other
    // projects, cycle-safe through `visited`, which is shared across the
    // test projects of the run so a shared reference is checked once) and
    // refuses, with the same SYT-RUN shape as the test assembly's own
    // refusal, a referenced project whose output dll on disk is older than
    // the inputs of its own tree. The test project itself is skipped: its
    // assembly is already compared against the whole closure above.
    // The closure is walked over canonical paths (#1079), so a cycle of
    // references ends instead of looping forever.
    private static void CheckReferencedAssemblies(
        TestProject project,
        string repositoryRoot,
        HashSet<string> visited,
        WalkContext context)
    {
        Queue<WalkedProject> queue = SeedWalk(project, out string? root);

        while (TryNextUnvisited(queue, visited, out WalkedProject walked, out string? canonical))
        {
            if (!TryReadProjectFile(canonical, root, walked, project, context, out XDocument? document))
            {
                // The project file of the test project itself may be missing
                // (its assembly is there, its project file is not) or a
                // referenced project file may not be readable: both fail the
                // walk closed, and the message names the file.
                continue;
            }

            string? directory = TryGetDirectory(canonical);
            if (directory is null)
            {
                continue;
            }

            foreach (string reference in ProjectReferencesOf(document!, directory, canonical, context))
            {
                queue.Enqueue(new WalkedProject(reference, canonical));
            }

            if (string.Equals(canonical, root, StringComparison.Ordinal))
            {
                continue;
            }

            CheckReferencedAssembly(canonical, directory, project, repositoryRoot, context);
        }
    }

    // One referenced project: its own output dll against its own inputs. A
    // project with no dll under bin that matches its file name (an
    // AssemblyName that differs from it, or an output outside bin) has no
    // assembly to compare.
    //
    // The comparison stops at the write time of the COPIED assembly (the
    // dll the build copied into the bin tree of the referenced project):
    // the content of that copy is not compared with the content of the
    // assembly it was copied from, so a copy that replaced a newer one
    // under the same name is not seen here (#1079). What the walk does see
    // is the write time of the copy against the write times of the inputs
    // of the project it was built from.
    private static void CheckReferencedAssembly(
        string projectPath,
        string projectDirectory,
        TestProject project,
        string repositoryRoot,
        WalkContext context)
    {
        int problemsBefore = context.ProblemCount;
        string? dll = NewestOutputDll(projectDirectory, Path.GetFileNameWithoutExtension(projectPath) + ".dll", context);
        if (dll is null)
        {
            // Fail-open edge: no dll under bin matching the project file
            // name (an AssemblyName that differs from it, or an output
            // outside bin) leaves the referenced assembly uncompared. A bin
            // tree that is missing or unreadable is not this case: the walk
            // refused it and named the folder, so the run failed closed on
            // it - that is a problem, not a skipped edge, and the advisory
            // stays silent about it (#1079).
            if (context.ProblemCount == problemsBefore)
            {
                context.ReportSkippedEdge("no dll under bin matching the project file name", projectPath);
            }

            return;
        }

        Staleness staleness = StalenessOf(
            NewestOwnInputTime(projectPath, repositoryRoot, context), WriteTimeOf(dll, context));
        if (staleness.Cause is StalenessCause.None)
        {
            return;
        }

        string relative = PathHelper.ToRepoRelative(projectPath, repositoryRoot);
        context.Problems.Add(new ToolProblem(
            "SYT-RUN",
            StaleMessage($"assembly of {relative}", $"referenced by {project.Name}", staleness, repositoryRoot)));
    }

    // The newest write time among the inputs of ONE project's own tree: its
    // project file, the files of its directory tree (its sources, the props
    // and targets next to it), the implicit Directory.* imports above it and
    // the explicit imports of its own file. Unlike `NewestInputTime` it does
    // not follow ProjectReference edges: the per-referenced-project
    // comparison (#1079) is about that one project's own inputs. The two
    // signals are kept apart (#1079): the files are the exact signal, the
    // folder times are the deletion signal.
    private static InputTimes NewestOwnInputTime(string projectPath, string repositoryRoot, WalkContext context)
    {
        string? directory = TryGetDirectory(projectPath);
        if (directory is null)
        {
            return InputTimes.None;
        }

        HashSet<string> visited = [with(PathComparer)];
        InputTimes newest = InputTimes.FileTime(WriteTimeOf(projectPath, context))
            .Merge(NewestProjectFileTime(directory, context));
        newest = newest.Merge(InputTimes.FileTime(NewestImplicitImportTime(directory, repositoryRoot, visited, projectPath, context)));
        newest = newest.Merge(InputTimes.FileTime(GlobalJsonTime(repositoryRoot, context)));

        FileRead read = ReadXmlFile(projectPath, out XDocument? document);
        if (read is not FileRead.Ok)
        {
            // The reference to this project was already refused by the walk
            // that reached it (the file cannot be read): there is nothing
            // more to compare here.
            return newest;
        }

        return newest.Merge(InputTimes.FileTime(NewestExplicitImportTime(document!, directory, directory, visited, projectPath, context)));
    }

    // The newest `<project file name>.dll` under the project's bin tree: the
    // path the build writes the assembly to (multi-targeting writes one per
    // framework; the newest of them is the one a fresh build wrote last).
    private static string? NewestOutputDll(string projectDirectory, string assemblyFileName, WalkContext context) =>
        NewestOutputDll(Path.Combine(projectDirectory, "bin"), assemblyFileName, 0, context);

    private static string? NewestOutputDll(string directory, string assemblyFileName, int depth, WalkContext context)
    {
        string? newest = null;
        DateTime newestTime = DateTime.MinValue;
        if (depth > MaxDirectoryDepth)
        {
            // Fail-open edge: the cap stops the bin walk (a symlink loop
            // must not hang the check); the files below it are not
            // compared. The edge is collected for the report's advisory
            // line (#1079).
            context.ReportSkippedEdge("the depth cap stopped the bin walk", directory);
            return newest;
        }

        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, assemblyFileName))
            {
                DateTime time = WriteTimeOf(file, context);
                if (time > newestTime)
                {
                    newestTime = time;
                    newest = file;
                }
            }

            foreach (string subdirectory in Directory.EnumerateDirectories(directory))
            {
                string? candidate = NewestOutputDll(subdirectory, assemblyFileName, depth + 1, context);
                if (candidate is null)
                {
                    continue;
                }

                DateTime time = WriteTimeOf(candidate, context);
                if (time > newestTime)
                {
                    newestTime = time;
                    newest = candidate;
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            // The folder is not on disk: the project was not built here (or
            // its output lives elsewhere), so the assembly this walk looks
            // for is not there. The walk fails closed and names the folder.
            // A rebuild creates the tree, so the message keeps the rebuild
            // prescription (#1079).
            context.ReportUnresolvedInput("folder", directory, "it does not exist");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be read holds no dll this walk could
            // compare: the walk fails closed and names the folder. A
            // rebuild does not change the permissions (#1079).
            context.ReportInputRebuildCannotFix("folder", directory, "it cannot be read");
        }

        return newest;
    }

    // The newest write time among the files of the project's own tree: its
    // sources and the props/targets next to it, and the write times of the
    // folders themselves. The build output folders (bin, obj) hold the
    // outputs of the build, never its inputs.
    //
    // The write time of a DIRECTORY is the deletion signal (#1079): a
    // deleted input leaves no file to compare, and the write time of the
    // directory that held it is what says so, because a directory's own
    // write time changes when an entry is added to or removed from it. The
    // directory time is kept apart from the file times (#1079): it changes
    // for reasons no build input explains (a fixture, a swap file, a
    // test-results folder, a checkout), so a refusal built on it alone
    // names that cause and the remedy that clears it, and the folders that
    // are never build inputs (TestResults, node_modules, the dot-folders)
    // are skipped whole, so their time is no signal at all.
    //
    // A folder that cannot be read fails the walk closed (#1079): the
    // files under it would never be compared, and a file that is never
    // compared is an input the walk does not see.
    private static InputTimes NewestProjectFileTime(string directory, WalkContext context) =>
        NewestProjectFileTime(directory, 0, context);

    private static InputTimes NewestProjectFileTime(string directory, int depth, WalkContext context)
    {
        InputTimes newest = InputTimes.None;
        if (depth > MaxDirectoryDepth)
        {
            // Fail-open edge: the cap stops the walk (a symlink loop must
            // not hang the check); the files below it are not compared. The
            // edge is collected for the report's advisory line (#1079).
            context.ReportSkippedEdge("the depth cap stopped the input walk", directory);
            return newest;
        }

        try
        {
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                if (IsInputFile(file))
                {
                    newest = newest.Merge(InputTimes.FileTime(WriteTimeOf(file, context)));
                }
            }

            // The directory's own write time is the deletion signal (#1079):
            // see the comment above NewestProjectFileTime.
            newest = newest.Merge(InputTimes.FolderTime(Directory.GetLastWriteTimeUtc(directory), directory));

            foreach (string subdirectory in Directory.EnumerateDirectories(directory))
            {
                string name = Path.GetFileName(subdirectory);
                if (name.Length is 0 || IsSkippedDirectory(name))
                {
                    continue;
                }

                newest = newest.Merge(NewestProjectFileTime(subdirectory, depth + 1, context));
            }
        }
        catch (DirectoryNotFoundException)
        {
            // The folder is gone: the files it held are not compared any
            // more. The walk fails closed and names the folder. A deleted
            // input stays deleted through a rebuild (#1079).
            context.ReportInputRebuildCannotFix("folder", directory, "it does not exist");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be read holds inputs the assembly can be
            // older than: the walk fails closed and names the folder. A
            // rebuild does not change the permissions (#1079).
            context.ReportInputRebuildCannotFix("folder", directory, "it cannot be read");
        }

        return newest;
    }

    // The newest write time among the props and targets the project imports
    // by path (the `<Import>` elements of its own file and of the files those
    // import). The two directory properties MSBuild sets for every file are
    // substituted; a path that still holds a property cannot be read from
    // disk here and fails the walk closed (an import the walk cannot follow
    // is an input the walk cannot compare).
    private static DateTime NewestExplicitImportTime(
        XDocument document,
        string fileDirectory,
        string projectDirectory,
        HashSet<string> visited,
        string declaringPath,
        WalkContext context)
    {
        DateTime newest = DateTime.MinValue;
        foreach (string import in ImportsOf(document, fileDirectory, projectDirectory, declaringPath, context))
        {
            if (!visited.Add(import))
            {
                continue;
            }

            newest = Newer(newest, WriteTimeOf(import, context));
            FileRead read = ReadXmlFile(import, out XDocument? imported);
            if (read is not FileRead.Ok)
            {
                context.ReportUnresolved("import", "imported by", import, ReasonOf(read), declaringPath);
                continue;
            }

            // Fail-open edge: references declared only in an imported
            // props/targets file are not followed (closing that would mean
            // re-evaluating the import graph the way MSBuild does). The
            // edges are collected for the report's advisory line (#1079).
            foreach (XElement element in ElementsNamed(imported!, "ProjectReference"))
            {
                string? include = element.Attribute("Include")?.Value;
                if (string.IsNullOrWhiteSpace(include))
                {
                    continue;
                }

                context.ReportSkippedEdge("the ProjectReference of an imported file is not followed", import, include);
            }

            string? importDirectory = TryGetDirectory(import);
            newest = Newer(newest, NewestExplicitImportTime(
                imported!, importDirectory ?? fileDirectory, projectDirectory, visited, import, context));
        }

        return newest;
    }

    // The newest write time among the props and targets MSBuild imports for
    // every project without being told to: the Directory.Build.props,
    // Directory.Build.targets and Directory.Packages.props above the project,
    // up to the repository root, and the imports those files make. A file
    // that is not on disk is not an import at all (MSBuild imports it only
    // when it is there); one that is on disk but cannot be read fails the
    // walk closed. A ProjectReference such a file declares itself is not
    // followed: the edge is reported as a skipped edge (#1079), so it is
    // named by the report's advisory line instead of a silent skip.
    private static DateTime NewestImplicitImportTime(
        string projectDirectory,
        string repositoryRoot,
        HashSet<string> visited,
        string declaringPath,
        WalkContext context)
    {
        DateTime newest = DateTime.MinValue;
        string root = PathHelper.NormalizeAbsolute(repositoryRoot).TrimEnd('/');
        string? current = projectDirectory;
        while (current is not null)
        {
            foreach (string name in _implicitImports)
            {
                string? candidate = TryGetFullPath(Path.Combine(current, name));
                if (candidate is null || !File.Exists(candidate) || !visited.Add(candidate))
                {
                    continue;
                }

                newest = Newer(newest, WriteTimeOf(candidate, context));
                FileRead read = ReadXmlFile(candidate, out XDocument? document);
                if (read is not FileRead.Ok)
                {
                    context.ReportUnresolved("import", "imported by", candidate, ReasonOf(read), declaringPath);
                    continue;
                }

                // Fail-open edge: a ProjectReference the implicit import
                // declares itself is not followed (closing that would mean
                // re-evaluating the import graph the way MSBuild does) - a
                // reference that comes from a Directory.Build.props is a
                // skipped edge of the report, never a silent skip (#1079).
                // The edges are collected for the report's advisory line.
                foreach (XElement element in ElementsNamed(document!, "ProjectReference"))
                {
                    string? include = element.Attribute("Include")?.Value;
                    if (string.IsNullOrWhiteSpace(include))
                    {
                        continue;
                    }

                    context.ReportSkippedEdge("the ProjectReference of an imported file is not followed", candidate, include);
                }

                newest = Newer(newest, NewestExplicitImportTime(document!, current, projectDirectory, visited, candidate, context));
            }

            if (PathHelper.PathsEqual(current, root) || !PathHelper.IsUnder(current, root))
            {
                break;
            }

            current = Path.GetDirectoryName(current);
        }

        return newest;
    }

    // The `<Import Project="...">` paths of a project or props file, resolved
    // the way MSBuild resolves them: against the directory of the file that
    // imports them. The path is canonical (#1079) and checked: an import
    // that cannot be resolved fails the walk closed.
    private static List<string> ImportsOf(
        XDocument document,
        string fileDirectory,
        string projectDirectory,
        string declaringPath,
        WalkContext context)
    {
        List<string> imports = [];
        foreach (XElement element in ElementsNamed(document, "Import"))
        {
            string? value = element.Attribute("Project")?.Value;
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            string text = value
                .Replace("$(MSBuildThisFileDirectory)", WithTrailingSeparator(fileDirectory), StringComparison.Ordinal)
                .Replace("$(MSBuildProjectDirectory)", WithTrailingSeparator(projectDirectory), StringComparison.Ordinal);
            string? canonical = ResolveItemPath(
                element, text, fileDirectory, "import", "imported by", declaringPath, context);
            if (canonical is null)
            {
                continue;
            }

            imports.Add(canonical);
        }

        return imports;
    }

    // One item path of a project file, resolved the way the walk reads it:
    // against `baseDirectory` (a `\` is a separator on every platform, so a
    // Windows-authored path resolves the same way here as it does on
    // Windows). The canonical path, or null when the item is not followed:
    // an unevaluated MSBuild property, a path that is not a path, and a
    // missing file are refused (fail closed - a conditioned one is not an
    // error, MSBuild takes it only when its condition holds).
    private static string? ResolveItemPath(
        XElement element,
        string value,
        string baseDirectory,
        string kind,
        string declaredBy,
        string declaringPath,
        WalkContext context)
    {
        if (value.Contains("$(", StringComparison.Ordinal))
        {
            // An unevaluated MSBuild property: the path is not a path
            // yet, and an item the walk cannot follow is an input the
            // walk cannot compare. The walk fails closed.
            context.ReportUnresolved(
                kind, declaredBy, value, "it holds an unevaluated MSBuild property", declaringPath);
            return null;
        }

        string candidate = Path.IsPathFullyQualified(value) ? AsNativePath(value) : Path.Combine(baseDirectory, AsNativePath(value));
        string? canonical = TryGetFullPath(candidate);
        if (canonical is null)
        {
            context.ReportUnresolved(kind, declaredBy, candidate, "it is not a valid path", declaringPath);
            return null;
        }

        if (!File.Exists(canonical))
        {
            // MSBuild takes the item only when its condition holds, and
            // the condition cannot be evaluated here: a conditioned item
            // of a file that is not on disk is not an error. An
            // unconditional item of a file that is not on disk is a build
            // error, and the walk fails closed on it.
            if (element.Attribute("Condition") is null)
            {
                context.ReportUnresolved(kind, declaredBy, canonical, "it does not exist", declaringPath);
            }

            return null;
        }

        return canonical;
    }

    // The `<ProjectReference Include="...">` paths of a project, resolved
    // against the project's own directory. The path is canonical (#1079) and
    // checked: a reference that cannot be resolved fails the walk closed - a
    // `\` is a separator on every platform, so a Windows-authored path
    // resolves the same way here as it does on Windows instead of dropping
    // out of the walk (and leaving its stale dll uncompared).
    private static List<string> ProjectReferencesOf(
        XDocument document,
        string projectDirectory,
        string declaringPath,
        WalkContext context)
    {
        List<string> references = [];
        foreach (XElement element in ElementsNamed(document, "ProjectReference"))
        {
            string? include = element.Attribute("Include")?.Value;
            if (string.IsNullOrWhiteSpace(include))
            {
                continue;
            }

            string? canonical = ResolveItemPath(
                element, include, projectDirectory, "reference", "referenced by", declaringPath, context);
            if (canonical is null)
            {
                continue;
            }

            references.Add(canonical);
        }

        return references;
    }

    private static IEnumerable<XElement> ElementsNamed(XDocument document, string name)
    {
        foreach (XElement element in document.Descendants())
        {
            if (element.Name.LocalName.Equals(name, StringComparison.Ordinal))
            {
                yield return element;
            }
        }
    }

    // The write time of a file, or DateTime.MinValue when the walk could not
    // read it. A file that is not on disk, or whose write time cannot be
    // read, fails the walk closed (#1079): the walk cannot compare it, and
    // an input the walk cannot compare is an input the walk does not see -
    // the refusal names the file. The callers reach a file only after it was
    // there (it was enumerated, or its existence was checked just before),
    // so a missing one is a file that vanished under the walk.
    private static DateTime WriteTimeOf(string path, WalkContext context)
    {
        try
        {
            // `File.GetLastWriteTimeUtc` answers 1601 for a file that is not
            // on disk, so the attributes are read first: they tell a missing
            // file (FileNotFoundException) from a file the walk may not read
            // (UnauthorizedAccessException).
            _ = File.GetAttributes(path);
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // The file is gone: the walk cannot compare it, so the run fails
            // closed and names it (#1079). A rebuild does not bring a
            // deleted input back (#1079).
            context.ReportInputRebuildCannotFix("file", path, "it does not exist");
            return DateTime.MinValue;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            context.ReportInputRebuildCannotFix("file", path, "it cannot be read");
            return DateTime.MinValue;
        }
    }

    // The write time of the `global.json` of the repository root: the SDK
    // resolver reads it (the build runs in the repository root and the
    // resolver walks up from there) and it pins the SDK the build uses, so
    // it is an input of every project of the repository (#1079). It is not
    // an import: it is JSON, not a project file, and the walk never parses
    // it - only its write time is compared. A repository without one has no
    // such input: the absence is checked here, before the read, because a
    // missing input fails the walk closed (#1079 minor) and a global.json
    // that was never there is not a missing one.
    private static DateTime GlobalJsonTime(string repositoryRoot, WalkContext context)
    {
        string root = PathHelper.NormalizeAbsolute(repositoryRoot).TrimEnd('/');
        string path = Path.Combine(root, "global.json");
        return File.Exists(path) ? WriteTimeOf(path, context) : DateTime.MinValue;
    }

    // The project file as XML, with how it could be read. The reader forbids
    // DTDs: a project file is XML, never a document that fetches what it
    // names.
    private static FileRead ReadXmlFile(string path, out XDocument? document)
    {
        document = null;
        string? full = TryGetFullPath(path);
        if (full is null)
        {
            return FileRead.NotAPath;
        }

        if (!File.Exists(full))
        {
            return FileRead.Missing;
        }

        try
        {
            XmlReaderSettings settings = new()
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            using FileStream stream = File.OpenRead(full);
            using XmlReader reader = XmlReader.Create(stream, settings);
            document = XDocument.Load(reader);
            return FileRead.Ok;
        }
        catch (XmlException)
        {
            return FileRead.NotXml;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return FileRead.Unreadable;
        }
    }

    // The canonical form of a path: absolute, with its `.` and `..` segments
    // collapsed, so that two spellings of one file are one file - the walk
    // compares canonical paths, and its visited sets (of canonical paths)
    // end a cycle of references. Null when the path is not a path at all (an
    // empty one, one with a character the platform does not allow).
    private static string? TryGetFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or PathTooLongException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    // Why a file of the walk could not be read, in the words of the refusal.
    private static string ReasonOf(FileRead read)
    {
        return read switch
        {
            FileRead.NotAPath => "it is not a valid path",
            FileRead.Missing => "it does not exist",
            FileRead.Unreadable => "it cannot be read",
            FileRead.NotXml => "it is not a project file",
            _ => "it cannot be read",
        };
    }

    private static string? TryGetDirectory(string path)
    {
        try
        {
            return Path.GetDirectoryName(path);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static bool IsInputFile(string path)
    {
        string extension = Path.GetExtension(path);
        foreach (string candidate in _inputExtensions)
        {
            if (extension.Equals(candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsOutputDirectory(string name) =>
        name.Equals("bin", StringComparison.OrdinalIgnoreCase) || name.Equals("obj", StringComparison.OrdinalIgnoreCase);

    // The folders the walk does not descend into (#1079): the build output
    // folders (bin, obj) hold the outputs of the build, never its inputs,
    // and the folders that are never build inputs either - the test-results
    // folder (a test run writes it), node_modules (the JavaScript
    // dependency tree) and the dot-folders (.git, .vs, .idea). Their own
    // write time changes for reasons no build input explains (a fixture, a
    // swap file, a checkout), so a refusal built on it could be false, and
    // nothing in them is an input: the walk skips them whole.
    private static bool IsSkippedDirectory(string name)
    {
        return IsOutputDirectory(name)
            || name.Equals("TestResults", StringComparison.OrdinalIgnoreCase)
            || name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith('.', StringComparison.Ordinal);
    }

    private static string WithTrailingSeparator(string directory)
    {
        return directory.EndsWith(Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? directory
            : directory + Path.DirectorySeparatorChar;
    }

    // A path as the platform spells it: MSBuild writes '/' on every platform
    // and a Windows-authored path writes '\'. Both are separators for the
    // walk (#1079): a Windows-authored path must resolve the same way here
    // as it does on Windows, or the reference drops out of the walk (and its
    // stale dll runs green).
    private static string AsNativePath(string path) =>
        path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

    // The two signals of a staleness walk (#1079): the newest FILE input
    // (a source, a project file, an import) and the newest FOLDER time
    // (the deletion signal: a directory's own write time changes when an
    // entry is added to or removed from it). The file time is the exact
    // signal; the folder time changes for reasons no build input explains
    // (a fixture, a swap file, a test-results folder, a checkout), so a
    // refusal built on the folder time alone names that cause and the
    // remedy that clears it, instead of the plain rebuild advice.
    // `FolderPath` names the folder whose time is the newest.
    private readonly record struct InputTimes(DateTime Files, DateTime Folders, string? FolderPath)
    {
        public static InputTimes None => new(Files: DateTime.MinValue, Folders: DateTime.MinValue, FolderPath: null);

        public static InputTimes FileTime(DateTime time) => new(Files: time, Folders: DateTime.MinValue, FolderPath: null);

        public static InputTimes FolderTime(DateTime time, string path) => new(Files: DateTime.MinValue, Folders: time, FolderPath: path);

        // The newer of the two signals, keeping the path of the folder whose
        // time is the newest.
        public InputTimes Merge(InputTimes other)
        {
            return this with
            {
                Files = Files > other.Files ? Files : other.Files,
                Folders = Folders > other.Folders ? Folders : other.Folders,
                FolderPath = Folders > other.Folders ? FolderPath : other.FolderPath,
            };
        }
    }

    // The staleness of one assembly against the inputs of a walk (#1079):
    // `None` (the assembly is not stale), `Input` (a build input is newer
    // than the assembly - the exact signal, and a rebuild rewrites the
    // output) or `Folder` (only the write time of a folder is newer - the
    // deletion signal: the assembly may still be current, and only a
    // rebuild that rewrites the outputs clears it).
    private readonly record struct Staleness(StalenessCause Cause, string? FolderPath)
    {
        public static Staleness None => new(Cause: StalenessCause.None, FolderPath: null);
    }

    private enum StalenessCause
    {
        None,
        Input,
        Folder,
    }

    // How a file of the walk could be read: read and parsed as XML, not a
    // path at all, not on disk, on disk but not readable, on disk but not
    // XML. Every status but Ok makes the walk fail closed on the file: a
    // file the walk cannot read has edges the walk cannot follow, and an
    // edge that is not followed is an input that is never compared.
    private enum FileRead
    {
        Ok,
        NotAPath,
        Missing,
        Unreadable,
        NotXml,
    }

    // One project file of the walk and the file that declared it: a file the
    // walk cannot resolve is reported naming the file that pointed at it.
    private readonly record struct WalkedProject(string Path, string DeclaredBy);

    // What one staleness walk shares: the repository the paths are reported
    // relative to, the problems found so far, the unresolvable paths
    // already reported (the same path is reached by several walks of a run)
    // and the edges the walk skipped without failing the run.
    private sealed class WalkContext
    {
        private readonly HashSet<string> _reported = [with(StringComparer.Ordinal)];

        // The fail-open edges of the walk (a referenced project with no dll
        // under bin matching its file name, a tree the depth cap stops,
        // references declared only in an imported file): the walk goes on,
        // and one advisory line in the report names them, so a reader sees
        // what was not compared (#1079). The set holds each edge once (the
        // same edge is skipped by several walks of a run).
        private readonly HashSet<string> _skippedEdges = [with(StringComparer.Ordinal)];

        public WalkContext(string repositoryRoot) => RepositoryRoot = repositoryRoot;

        public string RepositoryRoot { get; }

        public List<ToolProblem> Problems { get; } = [];

        // How many problems the walk has collected so far: the caller of a
        // walk step reads it before and after the step to tell a fail-open
        // edge (nothing was refused) from a refusal (the run failed closed
        // on it) - a refused edge is not a skipped edge (#1079).
        public int ProblemCount => Problems.Count;

        public IReadOnlyCollection<string> SkippedEdges => _skippedEdges;

        // One skipped edge of the walk: the reason, the path it happened at
        // and (for a reference declared in an imported file) the reference
        // as the file spells it. Report only - the run is not failed on it.
        public void ReportSkippedEdge(string reason, string path, string? detail = null)
        {
            _ = detail is null
                ? _skippedEdges.Add($"{reason}: {DisplayPath(path)}")
                : _skippedEdges.Add($"{reason}: {DisplayPath(path)} ({detail})");
        }

        // Report a path the walk cannot resolve, once per path: the run fails
        // closed on it, it never walks past it. The message names the path
        // that could not be resolved, the file that pointed at it and what
        // fixes the cause (`RemedyOf`) — one body with
        // `ReportUnresolvedOf`, which appends the pointer's relation here.
        public void ReportUnresolved(string kind, string relation, string path, string reason, string owner)
            => ReportUnresolvedOf(kind, path, reason, $"{RemedyOf(reason)} ({relation} {DisplayPath(owner)})");

        // The bin tree of a referenced project is not on disk: the project
        // was not built here, and a rebuild creates the tree - the message
        // keeps the rebuild prescription, unlike the deleted/unreadable
        // inputs, where a rebuild cannot fix the cause (#1079). Reported
        // once per path (the same path is reached by several walks of a
        // run).
        public void ReportUnresolvedInput(string kind, string path, string reason) =>
            ReportUnresolvedOf(kind, path, reason, "rebuild before running with --no-build");

        // A file or a folder of the walk is gone or cannot be read, and a
        // rebuild cannot fix that cause: a deleted input stays deleted and
        // permissions do not change with a rebuild (#1079). The message
        // says the cause and what does fix it, instead of prescribing the
        // rebuild loop. Reported once per path (the same path is reached by
        // several walks of a run).
        public void ReportInputRebuildCannotFix(string kind, string path, string reason) =>
            ReportUnresolvedOf(kind, path, reason, RemedyOf(reason));

        // The one refusal of an unresolved walk input, whatever the fix is:
        // once per path (the same path is reached by several walks of a
        // run), naming the input and the tail that says what fixes the
        // cause (#1079).
        private void ReportUnresolvedOf(string kind, string path, string reason, string remedy)
        {
            string key = kind + "|" + path;
            if (!_reported.Add(key))
            {
                return;
            }

            Problems.Add(new ToolProblem(
                "SYT-RUN",
                $"the {kind} {DisplayPath(path)} cannot be resolved: {reason}; {remedy}"));
        }

        // The project file of the walked project cannot be read: the walk
        // cannot compare the assembly against the inputs of the project, so
        // the run fails closed and names the file, with what fixes the
        // cause (`RemedyOf`).
        public void ReportUnreadableProjectFile(string path, string reason, string projectName)
        {
            string key = "project file|" + path;
            if (!_reported.Add(key))
            {
                return;
            }

            Problems.Add(new ToolProblem(
                "SYT-RUN",
                $"the project file {DisplayPath(path)} cannot be resolved: {reason}; {RemedyOf(reason)} (the test project {projectName})"));
        }

        // The tail of a refusal message: what fixes the cause. A deleted or
        // unreadable input stays deleted or unreadable through a rebuild
        // (#1079): the tail says so instead of prescribing the rebuild
        // loop. Every other reason keeps the rebuild prescription (a
        // rebuild rewrites the outputs the walk compares).
        private static string RemedyOf(string reason)
        {
            return reason switch
            {
                "it does not exist" => "a rebuild cannot fix this: restore it before running with --no-build",
                "it cannot be read" => "a rebuild cannot fix this: make it readable before running with --no-build",
                _ => "rebuild before running with --no-build",
            };
        }

        // A path as the message shows it: relative to the repository when it
        // is under it, and as it was written when it is not a path at all (an
        // unevaluated MSBuild property).
        private string DisplayPath(string path)
        {
            if (path.Contains("$(", StringComparison.Ordinal))
            {
                return path;
            }

            return PathHelper.ToRepoRelative(path, RepositoryRoot);
        }
    }

    private static DateTime Newer(DateTime left, DateTime right) => left > right ? left : right;

    private static string BuildEvidenceDirectoryOf(string tempRoot) => Path.Combine(tempRoot, "build");

    private static string RecordPathOf(string tempRoot, int buildNumber) =>
        Path.Combine(BuildEvidenceDirectoryOf(tempRoot), $"evidence-{buildNumber.ToString("D3", System.Globalization.CultureInfo.InvariantCulture)}.json");

    private static double RoundSeconds(double value) => Math.Round(value, 1, MidpointRounding.ToEven);
}
