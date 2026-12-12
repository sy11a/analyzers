namespace Sy11a.Test.Cli;

// Finds production projects that have no test-project reference in their
// R-061 inputs and therefore count as untested for rule R-061. "Tested"
// means at least one test project (one with `IsTestProject` /
// `IsTestingPlatformApplication` == "true") lists the production project
// in its `CountedReferences`; test-support projects (a tier but no test
// flag) do not count as referrers. A production project with no own
// Compile items is excluded: there is nothing for a test to exercise
// (review 2026-10-19). The list is returned sorted with
// `Ordinal`, the same comparer the graph reader uses.
internal static class UntestedProjects
{
    // 0001 R-061, 0002 session 2026-10-19, #456
    internal static IReadOnlyList<string> Find(
        IReadOnlyList<TestProjectFacts> facts,
        IReadOnlyDictionary<string, UntestedInputs> inputs,
        IReadOnlySet<string>? limitTo)
    {
        Dictionary<string, TestProjectFacts> factsByPath = TestProjectKind.ByNormalizedPath(facts);

        HashSet<string> untested = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, TestProjectFacts> entry in factsByPath)
        {
            string project = entry.Key;
            TestProjectFacts fact = entry.Value;

            if (!TestProjectKind.IsProduction(fact))
            {
                continue;
            }

            if (limitTo?.Contains(project) is false)
            {
                continue;
            }

            if (!inputs.TryGetValue(project, out UntestedInputs? projectInputs)
                || projectInputs.OwnCompileCount <= 0)
            {
                continue;
            }

            if (IsTestedByAnyTestProject(factsByPath, inputs, project))
            {
                continue;
            }

            _ = untested.Add(project);
        }

        return [.. untested.Order(StringComparer.Ordinal)];
    }

    private static bool IsTestedByAnyTestProject(
        IReadOnlyDictionary<string, TestProjectFacts> factsByPath,
        IReadOnlyDictionary<string, UntestedInputs> inputs,
        string productionProject)
    {
        foreach (KeyValuePair<string, TestProjectFacts> entry in factsByPath)
        {
            TestProjectFacts fact = entry.Value;
            if (!TestProjectKind.IsTest(fact))
            {
                continue;
            }

            if (inputs.TryGetValue(entry.Key, out UntestedInputs? testInputs)
                && testInputs.CountedReferences.Contains(productionProject))
            {
                return true;
            }
        }

        return false;
    }
}