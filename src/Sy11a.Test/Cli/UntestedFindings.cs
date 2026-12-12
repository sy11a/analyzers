using System.Globalization;
using Sy11a.Gate;

namespace Sy11a.Test.Cli;

// Maps the SYT-UNTESTED rule (0001 R-061) to findings the check report
// and the SARIF already speak: one error per production project that has
// no test project referencing it (`UntestedProjects.Find`). The path is
// reported in repo-relative form, the shape `MutateTargets.ProductionProjectDirectories`
// passes through `PathHelper.ToRepoRelative` (forward slashes on
// Windows, OS-native on Unix, repository-root prefix stripped).
internal static class UntestedFindings
{
    // 0001 R-061, 0002 session 2026-10-19, #456
    internal static List<Finding> For(string graphDirectory, string repositoryRoot, IReadOnlySet<string>? limitTo)
    {
        IReadOnlyList<TestProjectFacts> facts = TestFactsReader.Read(graphDirectory);
        IReadOnlyDictionary<string, UntestedInputs> inputs = UntestedInputsReader.Read(graphDirectory);
        IReadOnlyList<string> paths = UntestedProjects.Find(facts, inputs, limitTo);

        List<Finding> findings = [];
        foreach (string path in paths)
        {
            string relPath = PathHelper.ToRepoRelative(path, repositoryRoot);
            string message = string.Format(CultureInfo.InvariantCulture,
                "no test project references {0} (0001 R-061); a production project needs a direct reference from a test project with tests behind it",
                relPath);
            findings.Add(new Finding(
                "SYT-UNTESTED",
                "error",
                message,
                relPath,
                1,
                1,
                1,
                1,
                [],
                []));
        }

        return findings;
    }
}