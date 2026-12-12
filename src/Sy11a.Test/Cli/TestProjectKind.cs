using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// The shared production / test-project rule across the three call sites
// (`MutateTargets`, `AffectedRunInputsBuilder`, `UntestedProjects`):
// a project is a test when its `IsTestProject` / `IsTestingPlatformApplication`
// fact equals "true" (case-insensitive), and it is a production project when
// it is not a test and has no tier. Test-support projects carry a tier so the
// no-tier rule keeps them out of the production set. (R-090; 0001 R-061)
internal static class TestProjectKind
{
    internal static bool IsTest(TestProjectFacts fact)
    {
        return fact.IsTestProject.Equals("true", StringComparison.OrdinalIgnoreCase)
            || fact.IsTestingPlatformApplication.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsProduction(TestProjectFacts fact)
    {
        return !IsTest(fact)
            && fact.Tier.Trim().Length is 0;
    }

    // First fact per normalised project path wins; the multi-TFM dedupe both
    // callers need (a multi-targeted project produces one fact per TFM, and
    // every caller iterates the deduplicated values).
    internal static Dictionary<string, TestProjectFacts> ByNormalizedPath(IReadOnlyList<TestProjectFacts> facts)
    {
        Dictionary<string, TestProjectFacts> factsByPath = [with(StringComparer.Ordinal)];
        foreach (TestProjectFacts fact in facts)
        {
            _ = factsByPath.TryAdd(PathHelper.NormalizeAbsolute(fact.ProjectPath), fact);
        }

        return factsByPath;
    }
}
