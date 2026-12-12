using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class MutateTargetsChangedFilesTests
{
    // #317: git's raw key for a file named `a\b.cs` is `src/Lib/a\b.cs`; MutateCommand reads ChangedLines.Files' keys, which
    // ChangedLines now normalises to the '/' form every other consumer (project grouping, SARIF paths) uses.
    [Fact]
    public void GroupChangedFiles_SeesAChangedFileWithABackslashInItsNameUnderItsProductionProject()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a path separator on Windows");
        ChangedLines changed = new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["src/Lib/a\\b.cs"] = new(WholeFile: true, []),
            ["src/Lib/Plain.cs"] = new(WholeFile: true, []),
        }, NoRepositoryRoot.Value);

        IReadOnlyDictionary<string, IReadOnlyList<string>> grouped = MutateTargets.GroupChangedFilesByDeepestProductionProject(
            changed,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["Lib"] = "src/Lib" });

        Assert.Equal(["src/Lib/Plain.cs", "src/Lib/a/b.cs"], grouped["src/Lib"].Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.True(changed.IsChanged("src/Lib/a/b.cs"));
        Assert.True(changed.Files.ContainsKey("src/Lib/a/b.cs"));
    }
}
