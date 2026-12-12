using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The declared-read widening of the affected test selection (#1233): a test
// project that DECLARES it reads a changed repository file as text joins the
// selection, even when no ProjectReference connects it to the changed
// project.
//
// The miss it closes (#1206): `tests/Sy11a.Cli.SmallTests/ToolRootFile.cs`
// reads `src/<tool>/Cli/CliRoot.cs` as text. The affected selection walks
// the ProjectReference graph only (`AffectedSelector`), and no
// ProjectReference connects that test project to the tool project, so the
// changed file ran no test at all: local-ci passed and master went red.
//
// The evidence is the project's own DECLARATION: the
// `@(Sy11aTestRepositoryReads)` items of the project file and the
// `Sy11aTestRepositoryReadPatterns` property, written per project evaluation
// by `sy11a-test.targets` and read back by `ReadsReader`, plus the Include
// patterns the project file holds (MSBuild expands a wildcard in an item's
// Include at evaluation, so the pattern survives only in the project file).
// A declaration says what the test reads, so the widening needs no guess: the
// project that declares a read of a changed file reads it.
//
// The widening WIDENS the selection; it never narrows it and never replaces
// it. Today's projects keep their own reason, and the projects it adds carry
// a reason text of their own (`declared read`), because a declaration is not
// a ProjectReference edge. Every unclear case keeps today's selection (the
// fail-safe direction of the two narrowings, the other way round):
// - no change set (the caller has none: `mutate`);
// - no graph run dir (no evidence to read);
// - no project declares a read of a changed file, and every test project the
//   facts name has a declaration to read.
//
// A full selection is one the widening has nothing to add to: it runs every
// test project already.
//
// The widening reads the facts of the projects it adds, and a project with
// unusable facts is a tool problem: the run fails closed on it (the build's
// own test-gate rules fail on such a project first), and the project is not
// added. The problem of a project the core selection already reported is not
// reported twice.
//
// The build follows the selection: an added project is a build target of the
// run, so the run compiles it before it runs it.
//
// The widening also covers the projects whose declarations are MISSING: a
// test project the facts name and no `.reads.txt` names has no readable
// evidence, so what it reads cannot be ruled out, and it joins the run with
// a reason of its own. Missing evidence never skips a test.
//
// The Nothing-affected exit asks the widening before it gives up: a change
// set of files that no project owns (a catalog file, a release script)
// reaches no test project through the ProjectReference graph, and the test
// project that DECLARES it reads one of those files must still run (#1206,
// #1233). `DeclaresAnyOf` is that question, and it is the widening's own
// question: the same reads map and the same matching, so the answer and
// the widening cannot disagree.
//
// `Apply` is the one production entry point: the widening rule belongs to the
// selection, so the run's selection step names no type of its own for it and
// the widening stays in one place, beside the selection it widens.
internal static class DeclaredReadSelection
{
    // The reason text of a project the widening adds: the project is in the
    // run because it declares a read of a changed file. The text is its own
    // - not one of the graph's reasons ("changed", "dependent") - because a
    // declaration is not a ProjectReference edge.
    public const string Reason = "declared read";

    // The reason text of a project the widening adds because its declared
    // reads are UNKNOWN: the facts name the project, but no `.reads.txt`
    // names it (a failed evaluation, a targets file from before the
    // protocol). What such a project reads cannot be ruled out, so it runs;
    // the text says the evidence is missing, because no evidence is no
    // declaration either.
    public const string UnknownReason = "declared reads unknown (no .reads.txt)";

    public static AffectedTestSelection Apply(
        AffectedTestSelection today,
        IReadOnlyList<TestProjectFacts> facts,
        IReadOnlyList<string>? changedFiles,
        string? graphDirectory,
        string repositoryRoot,
        List<ToolProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(today);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(repositoryRoot);
        ArgumentNullException.ThrowIfNull(problems);

        if (changedFiles is null
            || changedFiles.Count is 0
            || graphDirectory is null)
        {
            return today;
        }

        IReadOnlyDictionary<string, IReadOnlySet<string>> reads = ReadsReader.Read(graphDirectory);
        (List<TestProject> declaring, List<TestProject> unknown) = WidenedProjects(
            today, facts, reads, changedFiles, repositoryRoot, problems);
        if (declaring.Count is 0 && unknown.Count is 0)
        {
            return today;
        }

        List<TestProject> testProjects = [.. today.TestProjects, .. declaring, .. unknown];
        List<RunProject> runProjects =
        [
            .. today.SelectedRunProjects,
            .. declaring.Select(project => new RunProject(project.Name, project.RepoRelativePath, Reason, Via: null)),
            .. unknown.Select(project => new RunProject(project.Name, project.RepoRelativePath, UnknownReason, Via: null)),
        ];

        // The build follows the selection: an added project is a build target
        // of the run, so the run compiles it before it runs it.
        List<string>? buildTargets = today.PerProjectBuildTargets is { } targets
            ? [.. targets, .. declaring.Select(project => project.ProjectPath), .. unknown.Select(project => project.ProjectPath)]
            : null;

        return new AffectedTestSelection(testProjects, runProjects, today.FullReason, buildTargets)
        {
            PolicyOnlyNote = today.PolicyOnlyNote,
        };
    }

    // Does any project declare a read of one of the changed files? The
    // Nothing-affected exit asks this before it gives up (#1206, #1233): a
    // change set of files that no project owns (a catalog file, a release
    // script) reaches no test project through the ProjectReference graph, so
    // the graph says Nothing while a test project that DECLARES it reads one
    // of those files has to run. The question is the widening's own: the same
    // reads map and the same matching the widening uses, so the answer and
    // the widening cannot disagree.
    public static bool DeclaresAnyOf(
        IReadOnlyList<string> changedFiles,
        string? graphDirectory,
        string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(changedFiles);
        ArgumentNullException.ThrowIfNull(repositoryRoot);

        if (changedFiles.Count is 0 || graphDirectory is null)
        {
            return false;
        }

        IReadOnlyDictionary<string, IReadOnlySet<string>> reads = ReadsReader.Read(graphDirectory);
        HashSet<string> changed = ChangedPaths(changedFiles);
        foreach ((string project, IReadOnlySet<string> declared) in reads)
        {
            if (DeclaresChange(project, declared, changed, repositoryRoot))
            {
                return true;
            }
        }

        return false;
    }

    // The projects the widening adds: the ones that declare a read of a
    // changed file and are not in the selection the widening widens, and the
    // ones whose declared reads are unknown (a test project the facts name
    // and no `.reads.txt` names). A project a narrowing dropped is among
    // the first: the narrowings narrow what the ProjectReference graph
    // reaches, and a declared read is no graph edge, so a project that
    // reads a changed file runs whatever the narrowings say about its
    // edges. It is among the second as well: its reads are unknown, so what
    // it reads cannot be ruled out, and the widening never skips a test.
    private static (List<TestProject> Declaring, List<TestProject> Unknown) WidenedProjects(
        AffectedTestSelection today,
        IReadOnlyList<TestProjectFacts> facts,
        IReadOnlyDictionary<string, IReadOnlySet<string>> reads,
        IReadOnlyList<string> changedFiles,
        string repositoryRoot,
        List<ToolProblem> problems)
    {
        HashSet<string> changed = ChangedPaths(changedFiles);
        HashSet<string> selected = SelectedPaths(today);

        HashSet<string> declaring = [with(StringComparer.Ordinal)];
        HashSet<string> evaluated = [with(StringComparer.Ordinal)];
        foreach ((string project, IReadOnlySet<string> declared) in reads)
        {
            string key = ProcessHelpers.NormalizePath(project);
            _ = evaluated.Add(key);
            if (selected.Contains(key))
            {
                continue;
            }

            // The declared read is an absolute path (MSBuild's
            // `%(FullPath)`) or the declaration as the project file wrote it
            // (a path relative to the project's directory, the spelling an
            // Include has); the changed file is repository-relative: the
            // read's repository-relative form is what the two share.
            if (DeclaresChange(project, declared, changed, repositoryRoot))
            {
                _ = declaring.Add(key);
            }
        }

        // A test project the facts name and no `.reads.txt` names has no
        // readable evidence: what it reads is unknown, so what it reads
        // cannot be ruled out. The project runs (missing evidence never
        // skips a test), and its reason says the evidence is missing.
        HashSet<string> unknown = UnknownReadProjects(facts, evaluated, selected);

        if (declaring.Count is 0 && unknown.Count is 0)
        {
            return ([], []);
        }

        // The facts decide what the declaring projects are. The problems of
        // the read are the run's own: a project with unusable facts fails the
        // run closed, and a problem the core selection already reported is
        // not reported twice.
        List<ToolProblem> readProblems = [];
        List<TestProject> added = TestProjectSelector.Select(facts, declaring, repositoryRoot, readProblems);
        List<TestProject> unknownAdded = TestProjectSelector.Select(facts, unknown, repositoryRoot, readProblems);
        foreach (ToolProblem problem in readProblems)
        {
            if (!problems.Contains(problem))
            {
                problems.Add(problem);
            }
        }

        return (added, unknownAdded);
    }

    // The projects whose declared reads are unknown: the facts name them,
    // but no `.reads.txt` does (a failed evaluation, a targets file from
    // before the protocol). A project the selection already holds keeps its
    // own reason, and a project a `.reads.txt` names is not among them.
    private static HashSet<string> UnknownReadProjects(
        IReadOnlyList<TestProjectFacts> facts,
        HashSet<string> evaluated,
        HashSet<string> selected)
    {
        HashSet<string> unknown = [with(StringComparer.Ordinal)];
        foreach (TestProjectFacts fact in facts)
        {
            string key = ProcessHelpers.NormalizePath(fact.ProjectPath);
            if (evaluated.Contains(key) || selected.Contains(key))
            {
                continue;
            }

            _ = unknown.Add(key);
        }

        return unknown;
    }

    // The declared read covers a changed file when the read names it: the
    // read's repository-relative form, segment by segment, with the same
    // segment count. A wildcard in the read matches the changed file's
    // segment (FileSystemName.MatchesSimpleExpression, ordinal), so a
    // declaration that holds a glob covers the files under it - including a
    // file the change set DELETED, which MSBuild's expansion of the glob no
    // longer names.
    private static bool CoversChange(
        string declared,
        string projectPath,
        HashSet<string> changed,
        string repositoryRoot)
    {
        string relative = PathHelper.ToRepoRelativeDeclaration(declared, projectPath, repositoryRoot);
        if (!HasWildcard(relative))
        {
            return changed.Contains(relative);
        }

        foreach (string file in changed)
        {
            if (MatchesPattern(relative, file))
            {
                return true;
            }
        }

        return false;
    }

    // The pattern names the file when the two have the same number of
    // segments and every segment of the pattern matches the file's segment.
    private static bool MatchesPattern(string pattern, string path)
    {
        string[] patternSegments = PathHelper.SplitSegments(pattern);
        string[] pathSegments = PathHelper.SplitSegments(path);
        if (patternSegments.Length != pathSegments.Length)
        {
            return false;
        }

        for (int index = 0; index < patternSegments.Length; index++)
        {
            if (!PathHelper.MatchesSegment(patternSegments[index], pathSegments[index]))
            {
                return false;
            }
        }

        return true;
    }

    // The wildcards of the file system's simple expression: '*' stands for any
    // run of characters, '?' for exactly one.
    private static bool HasWildcard(string path)
        => path.Contains('*', StringComparison.Ordinal) || path.Contains('?', StringComparison.Ordinal);

    // The project declares a changed file when one of its declared reads
    // names one: the reads the sidecar file holds, and the patterns the
    // project file holds. MSBuild expands a wildcard in an item's Include at
    // evaluation, so the item list names the files the glob matched and not
    // the glob - and a file the change set deleted is not among them.
    private static bool DeclaresChange(
        string project,
        IReadOnlySet<string> declared,
        HashSet<string> changed,
        string repositoryRoot)
    {
        foreach (string read in declared)
        {
            if (CoversChange(read, project, changed, repositoryRoot))
            {
                return true;
            }
        }

        foreach (string pattern in DeclaredReadPatterns.Read(project))
        {
            if (CoversChange(pattern, project, changed, repositoryRoot))
            {
                return true;
            }
        }

        return false;
    }

    // The changed files of the change set, in the spelling the change set
    // uses: the paths are repository-relative, so they compare with the
    // repository-relative form of a declared read.
    private static HashSet<string> ChangedPaths(IReadOnlyList<string> changedFiles)
    {
        HashSet<string> changed = [with(StringComparer.Ordinal)];
        foreach (string file in changedFiles)
        {
            string trimmed = file.Trim();
            if (trimmed.Length > 0)
            {
                _ = changed.Add(trimmed);
            }
        }

        return changed;
    }

    // The projects the selection holds: they are in the run with their own
    // reason, so the widening leaves them alone.
    private static HashSet<string> SelectedPaths(AffectedTestSelection today)
    {
        HashSet<string> selected = [with(StringComparer.Ordinal)];
        foreach (TestProject project in today.TestProjects)
        {
            _ = selected.Add(ProcessHelpers.NormalizePath(project.ProjectPath));
        }

        return selected;
    }
}
