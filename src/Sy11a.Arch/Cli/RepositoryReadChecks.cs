using Microsoft.CodeAnalysis;
using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// SYA1004 (#1233): a test project that names a repository path without
// declaring it in the `Sy11aTestRepositoryReads` item of its project file.
//
// The declaration is the evidence the affected selection widens with: a test
// project that reads a changed repository file as text must run even when no
// ProjectReference connects it to the changed project. A read the project does
// not declare is a read no change can reach - the miss of #1206, in the shape
// that keeps it from coming back.
//
// The rule scans the sources a test project runs for the paths they build
// from the repository root and compares each of them with the files the
// project declares. It needs no semantic model: the shape of the source says
// which path is built (`RepositoryReadScan`, `RepositoryPathReader`: the root
// finders `RepositoryRoot.Find()` and `FindRepositoryRoot()`, bare or on a
// receiver, a member named `RepositoryRoot`, the names that hold a path, the
// parameters every caller passes one to; `Path.Combine`, `Path.Join`,
// interpolation and concatenation). A path that starts anywhere else (a
// fixture directory, a temporary directory) is not a repository read.
//
// The sources a test project runs are its own and those of the test-support
// libraries it references (#1245: a project that declares
// `Sy11aTestSupport`, reached through ProjectReferences, transitively
// through other support libraries). A support library is no test project and
// declares no reads: the declaration that widens the selection is the
// referencing test project's, so a read in a support library is a read of
// every test project that references it, and each of them is told at the
// support library's source.
//
// The rule reports a read of a file (`RepositoryPathTarget`): a path that
// names a whole directory cannot be declared file by file, and a path whose
// first segment the rule cannot name cannot be located in the repository. A
// last segment the rule cannot know (a wildcard: the name the source builds at
// run time) may name a file, so it is reported like one - the declaration
// then names the files under that path.
internal static class RepositoryReadChecks
{
    private const string RuleId = "SYA1004";

    // The item the reading project declares its reads in (#1233); the same
    // name the test gate's targets file reads (sy11a-test.targets).
    private const string ReadsItemName = RecordedEvaluation.RepositoryReadsItem;

    // The property a test-support library declares (SY-TIERROLE): a library
    // only test projects reference.
    private const string TestSupportProperty = RecordedEvaluation.TestSupportProperty;

    public static void Run(
        RulePassContext context,
        HashSet<string>? allowedProjectPaths,
        List<Finding> findings,
        CancellationToken cancellationToken)
    {
        Dictionary<string, LoadedProject>? supports = null;
        foreach (ProjectData data in context.Projects)
        {
            LoadedProject project = data.Project;
            if (!project.IsTestProject || !IsAllowed(project, allowedProjectPaths))
            {
                continue;
            }

            supports ??= SupportProjects(context);
            IReadOnlyList<string> declared = DeclaredReads(context, project);
            List<SyntaxTree> trees = ScannedTrees(context.ReferenceReader, project, supports);
            foreach (RepositoryRead read in RepositoryReadScan.Reads(trees, context.RepositoryRoot, cancellationToken))
            {
                ReportRead(read, context.RepositoryRoot, project, declared, findings);
            }
        }
    }

    // The affected projects are the ones the run looks at (the same narrowing
    // SYA1001 and SYA1002 use); a null set means the whole solution.
    private static bool IsAllowed(LoadedProject project, HashSet<string>? allowedProjectPaths)
        => allowedProjectPaths?.Contains(ProcessHelpers.NormalizeFullPath(project.FilePath)) is not false;

    // The test-support libraries of the solution, by normalized project path.
    private static Dictionary<string, LoadedProject> SupportProjects(RulePassContext context)
    {
        Dictionary<string, LoadedProject> supports = [with(StringComparer.Ordinal)];
        foreach (ProjectData data in context.Projects)
        {
            LoadedProject project = data.Project;
            if (!project.IsTestProject
                && string.Equals(context.ReferenceReader.GetProperty(project.FilePath, TestSupportProperty).Trim(), "true", StringComparison.OrdinalIgnoreCase))
            {
                supports[ProcessHelpers.NormalizeFullPath(project.FilePath)] = project;
            }
        }

        return supports;
    }

    // The project's own sources, then those of every support library it
    // reaches; a source linked into the project and compiled in the library
    // too is scanned once.
    private static List<SyntaxTree> ScannedTrees(
        IProjectEvaluation reader,
        LoadedProject project,
        Dictionary<string, LoadedProject> supports)
    {
        List<SyntaxTree> trees = [.. project.Compilation.SyntaxTrees];
        HashSet<string> files = [with(StringComparer.Ordinal)];
        foreach (SyntaxTree tree in trees)
        {
            _ = files.Add(tree.FilePath);
        }

        foreach (LoadedProject support in ReferencedSupports(reader, project, supports))
        {
            foreach (SyntaxTree tree in support.Compilation.SyntaxTrees)
            {
                if (files.Add(tree.FilePath))
                {
                    trees.Add(tree);
                }
            }
        }

        return trees;
    }

    // The support libraries the project references, directly or through
    // other support libraries.
    private static List<LoadedProject> ReferencedSupports(
        IProjectEvaluation reader,
        LoadedProject project,
        Dictionary<string, LoadedProject> supports)
    {
        List<LoadedProject> reached = [];
        if (supports.Count is 0)
        {
            return reached;
        }

        HashSet<string> visited = [with(StringComparer.Ordinal)];
        Queue<string> pending = new([project.FilePath]);
        while (pending.TryDequeue(out string? current))
        {
            foreach (EvaluatedProjectReference reference in reader.Read(current))
            {
                string target = ProcessHelpers.NormalizeFullPath(reference.TargetPath);
                if (visited.Add(target) && supports.TryGetValue(target, out LoadedProject? support))
                {
                    reached.Add(support);
                    pending.Enqueue(support.FilePath);
                }
            }
        }

        return reached;
    }

    // The files the project declares it reads: the evaluated
    // `Sy11aTestRepositoryReads` items, as repository-relative paths. MSBuild
    // expands a glob into one item per file, so every item names one file.
    // The patterns the project declares in the
    // `Sy11aTestRepositoryReadPatterns` property: a declaration that holds a
    // glob names the files under it, and the glob is what the declaration
    // says (the expanded items do not name it). A declaration outside the
    // repository is not a repository read and is left out.
    private static IReadOnlyList<string> DeclaredReads(RulePassContext context, LoadedProject project)
    {
        List<string> declared = [];
        foreach (string path in context.ReferenceReader.ReadItems(project.FilePath, ReadsItemName))
        {
            if (PathHelper.IsUnder(path, context.RepositoryRoot))
            {
                declared.Add(PathHelper.ToRepoRelative(path, context.RepositoryRoot));
            }
        }

        string patterns = context.ReferenceReader.GetProperty(project.FilePath, RecordedEvaluation.RepositoryReadPatternsProperty);
        foreach (string pattern in ProjectItemPatterns.Split(patterns, project.FilePath))
        {
            string relative = PathHelper.ToRepoRelativeDeclaration(pattern, project.FilePath, context.RepositoryRoot);
            if (relative.Length is not 0)
            {
                declared.Add(relative);
            }
        }

        return declared;
    }

    // One read: the file it names, and whether the project declares that
    // file.
    private static void ReportRead(
        RepositoryRead read,
        string repositoryRoot,
        LoadedProject project,
        IReadOnlyList<string> declared,
        List<Finding> findings)
    {
        if (!RepositoryPathTarget.IsFileRead(read.Path, repositoryRoot) || IsDeclared(read.Path.Segments, declared))
        {
            return;
        }

        // The finding names its file repository-relative, like the other rules'
        // findings (SYA1001 `App/App.csproj`, SYA1003): a path of the machine the
        // check ran on would make the report differ from one run to the next.
        string relativePath = PathHelper.ToRepoRelative(read.FilePath, repositoryRoot);
        string pattern = string.Join('/', read.Path.Segments);
        findings.Add(NewFinding(read.Node, pattern, relativePath, project));
    }

    private static Finding NewFinding(
        SyntaxNode node,
        string pattern,
        string relativePath,
        LoadedProject project)
    {
        FileLinePositionSpan span = node.GetLocation().GetLineSpan();
        int line = span.StartLinePosition.Line + 1;
        int column = span.StartLinePosition.Character + 1;
        return new Finding(
            RuleId: RuleId,
            Level: "error",
            Message: $"test project '{project.Name}' reads the repository path '{pattern}' without declaring it; declare the files it reads in the project's {ReadsItemName} item",
            Path: relativePath,
            StartLine: line,
            StartColumn: column,
            EndLine: line,
            EndColumn: column,
            Projects: [project.Name],
            TargetFrameworks: []);
    }

    // The read is declared when one of the declarations names the path the
    // read names: segment by segment, a wildcard on either side matches the
    // other side.
    private static bool IsDeclared(IReadOnlyList<string> pattern, IReadOnlyList<string> declared)
    {
        foreach (string declaration in declared)
        {
            if (Matches(pattern, PathHelper.SplitSegments(declaration)))
            {
                return true;
            }
        }

        return false;
    }

    // The read pattern against one declaration:
    // - A wildcard-last read pattern names a file the rule cannot know, so
    //   the declaration must be of the same shape: the same number of
    //   segments, matched segment by segment. A declaration of more segments
    //   (`src/*` against `src/Sy11a.Gate/Settings/x`) is no declaration of
    //   it.
    // - A declaration that holds a wildcard is the pattern of a whole path,
    //   not a prefix of one: the same number of segments, matched segment by
    //   segment.
    // - A declared file may name more than the read names (the read names a
    //   prefix of the file's path), as before.
    private static bool Matches(IReadOnlyList<string> pattern, IReadOnlyList<string> declaration)
    {
        if (HasWildcardLast(pattern) || RepositoryReadPath.AnyWildcard(declaration))
        {
            return pattern.Count == declaration.Count && PrefixMatches(pattern, declaration);
        }

        if (pattern.Count > declaration.Count)
        {
            return false;
        }

        return PrefixMatches(pattern, declaration);
    }

    // The pattern's segments against the declaration's: a wildcard on either
    // side matches the other side (FileSystemName.MatchesSimpleExpression,
    // ordinal).
    private static bool PrefixMatches(IReadOnlyList<string> pattern, IReadOnlyList<string> declaration)
    {
        for (int index = 0; index < pattern.Count; index++)
        {
            if (!PathHelper.SegmentsMatch(pattern[index], declaration[index]))
            {
                return false;
            }
        }

        return true;
    }

    // The read names a file the rule cannot know: the last segment of the
    // pattern holds a wildcard.
    private static bool HasWildcardLast(IReadOnlyList<string> pattern)
        => pattern.Count > 0 && RepositoryReadPath.HasWildcard(pattern[^1]);
}
