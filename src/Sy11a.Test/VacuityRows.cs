namespace Sy11a.Test;

// The candidate rows of the vacuity check (#1120), pure: no process starts,
// no git. A candidate is a touched test key (TestChangeAnalysis.TouchedTestKeys)
// in an eligible test project whose method really changed:
//  - a touched key whose BodyHash equals its base hash is dropped (format,
//    comments, the Pins marker alone);
//  - a new key whose BodyHash equals that of a base key of the same project
//    that vanished at the head is a rename or a move and is dropped; each
//    vanished key stands in for one new key only;
//  - a method with Skip at the head is excluded.
// Project keys are repository-relative project directories, as
// TestChangeAnalyzer.ProjectOf yields them.
internal static class VacuityRows
{
    // The small and medium test projects that reference, directly or
    // transitively, one of the touched production projects. `testProjects`
    // maps a test project key to its tier; `directReferences` gives the
    // project keys a project references.
    public static IReadOnlySet<string> EligibleTestProjects(
        IReadOnlyDictionary<string, string> testProjects,
        IReadOnlyCollection<string> touchedProductionProjects,
        Func<string, IReadOnlyList<string>> directReferences)
    {
        ArgumentNullException.ThrowIfNull(testProjects);
        ArgumentNullException.ThrowIfNull(touchedProductionProjects);
        ArgumentNullException.ThrowIfNull(directReferences);

        HashSet<string> eligible = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, string> entry in testProjects)
        {
            if (!IsEligibleTier(entry.Value))
            {
                continue;
            }

            if (Reaches(entry.Key, touchedProductionProjects, directReferences))
            {
                _ = eligible.Add(entry.Key);
            }
        }

        return eligible;
    }

    public static IReadOnlyList<VacuityRow> Compute(
        IReadOnlySet<string> touchedKeys,
        IReadOnlyDictionary<string, TestMethodIndex> baseIndexes,
        IReadOnlyDictionary<string, TestMethodIndex> headIndexes,
        Func<string, string?> baseProjectOf,
        Func<string, string?> headProjectOf,
        IReadOnlySet<string> eligibleProjects)
    {
        ArgumentNullException.ThrowIfNull(touchedKeys);
        ArgumentNullException.ThrowIfNull(baseIndexes);
        ArgumentNullException.ThrowIfNull(headIndexes);
        ArgumentNullException.ThrowIfNull(baseProjectOf);
        ArgumentNullException.ThrowIfNull(headProjectOf);
        ArgumentNullException.ThrowIfNull(eligibleProjects);

        Dictionary<string, Dictionary<string, TestMethodDeclaration>> baseByProject = ByProject(baseIndexes, baseProjectOf);
        Dictionary<string, Dictionary<string, (string Path, TestMethodDeclaration Declaration)>> headByProject =
            HeadByProject(headIndexes, headProjectOf);

        List<VacuityRow> rows = [];
        foreach (string project in headByProject.Keys.Order(StringComparer.Ordinal))
        {
            if (!eligibleProjects.Contains(project))
            {
                continue;
            }

            Dictionary<string, (string Path, TestMethodDeclaration Declaration)> head = headByProject[project];
            Dictionary<string, TestMethodDeclaration> baseTests = baseByProject.GetValueOrDefault(project) ?? [with(global::System.StringComparer.Ordinal)];
            List<TestMethodDeclaration> vanished = [.. baseTests.Values
                .Where(b => !head.ContainsKey(b.Key))
                .OrderBy(static b => b.Key, StringComparer.Ordinal),];

            foreach (KeyValuePair<string, (string Path, TestMethodDeclaration Declaration)> entry in head
                .OrderBy(static e => e.Key, StringComparer.Ordinal))
            {
                if (!touchedKeys.Contains(entry.Key) || entry.Value.Declaration.Skipped)
                {
                    continue;
                }

                TestMethodDeclaration declaration = entry.Value.Declaration;
                if (baseTests.TryGetValue(entry.Key, out TestMethodDeclaration? baseDeclaration))
                {
                    if (!string.Equals(baseDeclaration.BodyHash, declaration.BodyHash, StringComparison.Ordinal))
                    {
                        rows.Add(new VacuityRow(entry.Key, entry.Value.Path, project, declaration, baseDeclaration));
                    }

                    continue;
                }

                int renamedFrom = vanished.FindIndex(b => string.Equals(b.BodyHash, declaration.BodyHash, StringComparison.Ordinal));
                if (renamedFrom >= 0)
                {
                    vanished.RemoveAt(renamedFrom);
                    continue;
                }

                rows.Add(new VacuityRow(entry.Key, entry.Value.Path, project, declaration, Base: null));
            }
        }

        return rows;
    }

    private static bool IsEligibleTier(string tier) =>
        string.Equals(tier, "small", StringComparison.Ordinal) || string.Equals(tier, "medium", StringComparison.Ordinal);

    private static bool Reaches(
        string start,
        IReadOnlyCollection<string> targets,
        Func<string, IReadOnlyList<string>> directReferences)
    {
        HashSet<string> visited = [with(StringComparer.Ordinal), start];
        Queue<string> queue = new([start]);
        while (queue.Count > 0)
        {
            foreach (string reference in directReferences(queue.Dequeue()))
            {
                if (targets.Contains(reference, StringComparer.Ordinal))
                {
                    return true;
                }

                if (visited.Add(reference))
                {
                    queue.Enqueue(reference);
                }
            }
        }

        return false;
    }

    private static Dictionary<string, Dictionary<string, TestMethodDeclaration>> ByProject(
        IReadOnlyDictionary<string, TestMethodIndex> indexes,
        Func<string, string?> projectOf)
    {
        Dictionary<string, Dictionary<string, TestMethodDeclaration>> byProject = [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, TestMethodIndex> entry in indexes)
        {
            string? project = projectOf(entry.Key);
            if (project is null)
            {
                continue;
            }

            if (!byProject.TryGetValue(project, out Dictionary<string, TestMethodDeclaration>? tests))
            {
                tests = [with(StringComparer.Ordinal)];
                byProject[project] = tests;
            }

            foreach (KeyValuePair<string, TestMethodDeclaration> method in entry.Value.Methods)
            {
                tests[method.Key] = method.Value;
            }
        }

        return byProject;
    }

    private static Dictionary<string, Dictionary<string, (string Path, TestMethodDeclaration Declaration)>> HeadByProject(
        IReadOnlyDictionary<string, TestMethodIndex> indexes,
        Func<string, string?> projectOf)
    {
        Dictionary<string, Dictionary<string, (string Path, TestMethodDeclaration Declaration)>> byProject =
            [with(StringComparer.Ordinal)];
        foreach (KeyValuePair<string, TestMethodIndex> entry in indexes)
        {
            string? project = projectOf(entry.Key);
            if (project is null)
            {
                continue;
            }

            if (!byProject.TryGetValue(project, out Dictionary<string, (string Path, TestMethodDeclaration Declaration)>? tests))
            {
                tests = [with(StringComparer.Ordinal)];
                byProject[project] = tests;
            }

            foreach (KeyValuePair<string, TestMethodDeclaration> method in entry.Value.Methods)
            {
                tests[method.Key] = (entry.Key, method.Value);
            }
        }

        return byProject;
    }
}
