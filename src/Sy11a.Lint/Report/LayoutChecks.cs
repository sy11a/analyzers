using Sy11a.Gate;

namespace Sy11a.Lint.Report;

// SY-LAYOUT (DF-001, operator 2026-10-22): a test project lives under tests/, a
// production project does not. Tests and production are kept apart on disk so a
// reader, an agent and a CI glob tell them apart by folder instead of by a name
// suffix, and the one exception is a library only test projects reference.
//
// Both facts come from the build, not from the folder: the recorded tier inputs
// decide what a project is (RepositoryChecks.IsTestOrSupportProject, or a
// non-empty Sy11aTestTier), and only then does its first path segment under the
// layout root decide where it belongs. Silent without a layout root or without a
// recorded project path - there is nothing to measure against. Profile mode
// leaves the layout root null on purpose (decision 0008), so this stays a
// corpus-repository rule.
internal static class LayoutChecks
{
    private const string RuleId = "SY-LAYOUT";
    private const string TestsSegment = "tests";

    // One report per distinct project file: a multi-targeted project appears in
    // the run once per target framework and its path decides once.
    public static void ScanAll(CheckState state, IReadOnlyList<CompiledProject> projects,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (state.LayoutRoot is not { } layoutRoot)
        {
            return;
        }

        string root = PathHelper.NormalizeAbsolute(layoutRoot);
        HashSet<string> reported = [with(StringComparer.Ordinal)];
        foreach (CompiledProject project in projects)
        {
            ScanProject(state, project, root, reported, groups);
        }
    }

    private static void ScanProject(CheckState state, CompiledProject project, string root,
        HashSet<string> reported, Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (project.ProjectPath is not { } projectPath)
        {
            return;
        }

        string normalized = PathHelper.NormalizeAbsolute(projectPath);
        if (!reported.Add(normalized))
        {
            return;
        }

        if (IsTestProject(project))
        {
            ScanTestProject(state, project, root, normalized, groups);
            return;
        }

        ScanProductionProject(state, project, root, normalized, groups);
    }

    private static void ScanTestProject(CheckState state, CompiledProject project, string root, string normalized,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (IsUnderTests(root, normalized) is true)
        {
            return;
        }

        Report(state, project, $"{UntrustedSpellingNote.Neutralise(project.ProjectName)} is a test project outside tests/; move it under tests/", groups);
    }

    private static void ScanProductionProject(CheckState state, CompiledProject project, string root, string normalized,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
    {
        if (IsUnderTests(root, normalized) is false || IsTestSupportLibrary(state, normalized, root))
        {
            return;
        }

        Report(state, project, $"{UntrustedSpellingNote.Neutralise(project.ProjectName)} is a production project under tests/; move it out of tests/ (only a library referenced by test projects alone may live there)", groups);
    }

    // The build's own answer to "is this a test project", read the same way the
    // tier checks read it: a test or test-support flag, or a declared tier (a
    // non-test project with a tier is test support). A project with neither is
    // production whatever it is called.
    private static bool IsTestProject(CompiledProject project)
    {
        return RepositoryChecks.IsTestOrSupportProject(project)
            || !string.IsNullOrWhiteSpace(PackageLocation.GetProperty(project, PackageLocation.Properties.TestTier));
    }

    // The one production project allowed under tests/: a library at least one
    // project references, where every direct dependent is itself under tests/.
    // Nothing about its own name or flags is consulted.
    private static bool IsTestSupportLibrary(CheckState state, string projectPath, string root)
    {
        if (state.ProjectDependents is not { } dependents
            || !dependents.TryGetValue(projectPath, out IReadOnlyList<string>? direct)
            || direct.Count is 0)
        {
            return false;
        }

        foreach (string dependent in direct)
        {
            if (IsUnderTests(root, PathHelper.NormalizeAbsolute(dependent)) is not true)
            {
                return false;
            }
        }

        return true;
    }

    // True when the first path segment of `path` relative to the layout root is
    // exactly `tests`; null when either path cannot be resolved (a link cycle,
    // a chain of more than 40 links, or access denied on a link), and every
    // caller fails closed with a finding. A path outside the root is not under
    // tests/, and the comparison is ordinal: the operator-approved rule names
    // one folder. Both paths are already normalized absolute paths with no `.`
    // or `..` segment, so ResolveFinal's precondition holds and it resolves
    // symlinks.
    private static bool? IsUnderTests(string root, string path)
    {
        if (PathHelper.ResolveFinal(root) is not { } resolvedRoot || PathHelper.ResolveFinal(path) is not { } resolvedPath)
        {
            return null;
        }

        string relative = Path.GetRelativePath(resolvedRoot, resolvedPath).Replace('\\', '/');
        string[] segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 0 && string.Equals(segments[0], TestsSegment, StringComparison.Ordinal);
    }

    private static void Report(CheckState state, CompiledProject project, string message,
        Dictionary<ReportBuilder.FindingKey, ReportBuilder.Accumulator> groups)
        => BypassScanner.AddFinding(groups, RuleId, message, state.RepositoryRoot, project.ProjectPath!, 1, 1, project);
}