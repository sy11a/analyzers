using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// Selects the test projects from the graph facts. A test project is one whose
// isTestProject or isTestingPlatformApplication fact is "true" (case-insensitive).
// The runAlone fact rides along on the selected project: only the literal
// "true" (case-insensitive) marks a project that must run alone; anything else
// (empty, false, a typo) is not run alone.
// A project with a tier but no test flag is test support: it never runs, and it
// never fails the gate, whatever its record count. For test projects, an invalid
// tier, a duplicate record or an outer build (TargetFrameworks set) is a tool
// problem naming the project (the build would fail on SYT0001 first; this fails
// closed as well).
internal static class TestProjectSelector
{
    public static List<TestProject> Select(
        IReadOnlyList<TestProjectFacts> facts,
        HashSet<string>? allowedProjectPaths,
        string repositoryRoot,
        List<ToolProblem> problems)
    {
        List<TestProject> selected = [];

        // The machine's total memory, read once for the selection: the
        // ceiling of a project's clamped threshold.
        long? totalBytes = TestMemoryGuard.ReadTotalBytes();
        foreach (IGrouping<string, TestProjectFacts> group in facts
            .GroupBy(f => ProcessHelpers.NormalizePath(f.ProjectPath), StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            string projectPath = group.Key;
            if (allowedProjectPaths?.Contains(projectPath) is false)
            {
                continue;
            }

            TestProject? project = SelectProject(projectPath, [.. group], repositoryRoot, problems, totalBytes);
            if (project is not null)
            {
                selected.Add(project);
            }
        }

        return selected;
    }

    // One project's facts: the test flags come first (a non-test project, e.g. test
    // support recorded once per target framework, must never fail the gate here),
    // then the duplicate-record, tier and outer-build checks fail closed.
    private static TestProject? SelectProject(
        string projectPath,
        List<TestProjectFacts> entries,
        string repositoryRoot,
        List<ToolProblem> problems,
        long? totalBytes)
    {
        TestProjectFacts entry = entries[0];
        if (!IsTrue(entry.IsTestProject) && !IsTrue(entry.IsTestingPlatformApplication))
        {
            return null;
        }

        if (entries.Count > 1)
        {
            problems.Add(new ToolProblem(
                "SYT-PROJECT",
                $"{Path.GetFileNameWithoutExtension(projectPath)} was recorded {entries.Count} times (one target framework or less is required)"));
            return null;
        }

        if (!TierLimits.TryGet(entry.Tier, out TestTierLimit tier))
        {
            problems.Add(new ToolProblem(
                "SYT-PROJECT",
                $"{Path.GetFileNameWithoutExtension(projectPath)} has Sy11aTestTier '{entry.Tier}'; the tier must be exactly small, medium or large"));
            return null;
        }

        // A non-empty TargetFrameworks (even a single framework) records an outer
        // build whose TargetPath has no framework folder: a test project must set
        // TargetFramework.
        if (entry.TargetFrameworks.Length > 0)
        {
            problems.Add(new ToolProblem(
                "SYT-PROJECT",
                $"{Path.GetFileNameWithoutExtension(projectPath)} sets TargetFrameworks; a test project must set TargetFramework"));
            return null;
        }

        if (entry.TargetPath.Length is 0)
        {
            problems.Add(new ToolProblem(
                "SYT-PROJECT",
                $"{Path.GetFileNameWithoutExtension(projectPath)} was recorded without a TargetPath"));
            return null;
        }

        // The project's own memory threshold (Sy11aTestMemoryMb), clamped to
        // [512 MiB, MemTotal]: a consumer's value is bounded, and a clamped
        // value is named in the run's notes. A project that gives no value
        // (or a value that does not parse) keeps the default threshold.
        long? givenMegabytes = TestMemoryGuard.TryParseMegabytes(entry.MemoryMb);
        long memoryThresholdBytes = givenMegabytes is { } megabytes
            ? TestMemoryGuard.ClampedThresholdBytes(megabytes, totalBytes)
            : TestMemoryGuard.DefaultThresholdBytes;
        return new TestProject(
            Path.GetFileNameWithoutExtension(projectPath),
            projectPath,
            PathHelper.ToRepoRelative(projectPath, repositoryRoot),
            entry.TargetPath,
            tier,
            IsTrue(entry.RunAlone),
            memoryThresholdBytes,
            givenMegabytes);
    }

    private static bool IsTrue(string value) => value.Equals("true", StringComparison.OrdinalIgnoreCase);
}
