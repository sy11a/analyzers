using Sy11a.Gate;

namespace Sy11a.Lint.Report;

internal static class BypassScanner
{
    private const string BypassLevel = "error";
    internal const string SetOutsideRepoSuffix = " (set outside the repository's build files)";

    public static void ScanAll(CheckState state, IReadOnlyList<CompiledProject> projects,
        RuleCatalog catalog,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        BypassFileCache cache = new(state.RepositoryRoot, state.Tracked, state.SelfPolicy, state.ConfigFiles);
        // #1246 ruling 1: the files the projects imported join the scanned set
        // before any scan reads it.
        cache.AddImportedBuildFiles(projects);
        foreach (CompiledProject project in projects)
        {
            ScanProject(state, project, catalog, cache, groups);
        }
    }

    private static void ScanProject(CheckState state, CompiledProject project,
        RuleCatalog catalog, BypassFileCache cache, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        PragmaScanner.Scan(state.RepositoryRoot, project, cache, groups);
        BuildFileScanner.ScanNoWarn(state.RepositoryRoot, project, catalog, cache, groups);
        ConfigFileScanner.Scan(state, project, catalog, cache, groups);
        BuildFileScanner.ScanBuildProp(state, project, cache, groups);
        BuildFileScanner.ScanRepoStopGapBuildProperties(state, project, cache, groups);
    }

    internal static void AddFinding(Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups, string ruleId,
        string message, string repositoryRoot, string absolutePath, int line, int column,
        CompiledProject project)
        => AddFinding(groups, ruleId, message, repositoryRoot, absolutePath, line, column, line, column, project);

    // opus-fix-mb34 MC1: an anchor can be a line range, not only a point - the
    // profile-mode changed-line check tests the whole range
    // (ChangedLines.Touches), so a finding anchored over an element's lines
    // reads as NEW when any line of the element changed.
    internal static void AddFinding(Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups, string ruleId,
        string message, string repositoryRoot, string absolutePath, int startLine, int startColumn, int endLine, int endColumn,
        CompiledProject project)
    {
        string repoPath = PathHelper.MakeRepoRelative(absolutePath, repositoryRoot);
        ReportBuilder.AddToGroup(groups, ruleId, BypassLevel, message, repoPath,
            startLine, startColumn, endLine, endColumn, project);
    }

    // T2b, fail closed: the fallback anchors at the <Import> elements that
    // could have pulled in the file the value was set in whenever that file
    // cannot hold a finding (BypassFileCache.ImportAnchors: outside the
    // repository, missing at lint time, build output). The record does not
    // name the defining import, so EVERY candidate anchors a copy of the
    // finding: a candidate on a changed line then reads as new in diff /
    // profile mode and no unchanged candidate can hide it. Only when no
    // import yields an anchor does it stay at the project file, line 1. The
    // message is unchanged either way.
    internal static void AddProjectFileFallback(string repositoryRoot, CompiledProject project,
        string ruleId, string baseMessage, BypassFileCache cache,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        string fallbackMessage = baseMessage + SetOutsideRepoSuffix;
        IReadOnlyList<(string File, int Line, int Column)> anchors = cache.ImportAnchors(project);
        if (anchors.Count is 0)
        {
            string path = project.ProjectPath ?? project.ProjectName;
            AddFinding(groups, ruleId, fallbackMessage, repositoryRoot, path, 1, 1, project);
            return;
        }

        foreach ((string file, int line, int column) in anchors)
        {
            AddFinding(groups, ruleId, fallbackMessage, repositoryRoot, file, line, column, project);
        }
    }
}
