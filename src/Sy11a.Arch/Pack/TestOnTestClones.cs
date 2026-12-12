using Microsoft.CodeAnalysis;
using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.Pack;

// The review pack points the reviewer at reuse candidates in the changed
// code (0005 R-004, 0004 R-042). A Type 3 clone whose two sides both lie
// in files of test projects is duplicated arrange code between test
// classes: common, rarely worth a review item, and on a real repository
// it drowned the production clones (#446). The Advisory section and the
// catalog suggestions built from its clones leave such a pair out. A
// clone with a production side stays, and so does a clone whose file is
// not a document of the solution; a file that several projects share
// (linked source) counts as test code only when every project that holds
// it is a test project.
internal static class TestOnTestClones
{
    public static IReadOnlyList<CloneRow> Exclude(
        IReadOnlyList<CloneRow> clones,
        LoadedSolution loaded,
        string repositoryRoot)
    {
        ArgumentNullException.ThrowIfNull(clones);
        ArgumentNullException.ThrowIfNull(loaded);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);

        if (clones.Count is 0)
        {
            return clones;
        }

        HashSet<string> testOnlyFiles = TestOnlyFiles(loaded);
        List<CloneRow> kept = [with(clones.Count)];
        foreach (CloneRow clone in clones)
        {
            bool testOnTest = testOnlyFiles.Contains(TouchedSetBuilder.IndexKey(clone.FirstRelative, repositoryRoot))
                && testOnlyFiles.Contains(TouchedSetBuilder.IndexKey(clone.SecondRelative, repositoryRoot));
            if (!testOnTest)
            {
                kept.Add(clone);
            }
        }

        return kept;
    }

    // The absolute keys (`TouchedSetBuilder.BuildDocumentIndex`'s form) of
    // the documents that only test projects hold.
    private static HashSet<string> TestOnlyFiles(LoadedSolution loaded)
    {
        HashSet<string> testFiles = [with(StringComparer.Ordinal)];
        HashSet<string> productionFiles = [with(StringComparer.Ordinal)];
        foreach (LoadedProject project in loaded.Projects)
        {
            HashSet<string> target = project.IsTestProject ? testFiles : productionFiles;
            foreach (Document document in loaded.Solution.GetProject(project.ProjectId)?.Documents ?? [])
            {
                if (!string.IsNullOrEmpty(document.FilePath))
                {
                    _ = target.Add(PathHelper.NormalizeAbsolute(document.FilePath));
                }
            }
        }

        testFiles.ExceptWith(productionFiles);
        return testFiles;
    }
}
