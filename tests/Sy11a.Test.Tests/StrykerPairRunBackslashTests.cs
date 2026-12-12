using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// #317: git reports a file literally named `App\a.cs` (legal on Linux and macOS) under its raw key; ChangedLines
// normalises the key to `App/a.cs`, so the read of the file has to go back to the raw name through GetDiskPath.
public sealed class StrykerPairRunBackslashTests : IDisposable
{
    private const string Text = "one\ntwo\nthree\nfour\n";

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    private static ChangedLines Changed(string rawKey, ChangedFileLines lines)
        => new(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal) { [rawKey] = lines }, NoRepositoryRoot.Value);

    [Fact]
    public void BuildPatternsForFiles_WholeFileWithABackslashInItsName_ReadsTheFileAndCountsItsLines()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a path separator on Windows");
        _ = _repo.WriteFile("App\\a.cs", Text);
        ChangedLines changed = Changed("App\\a.cs", new ChangedFileLines(WholeFile: true, []));

        StrykerPairRun.MutatePatterns built = StrykerPairRun.BuildPatternsForFiles("App", ["App/a.cs"], changed, _repo.Path);

        Assert.Equal(["**/a.cs"], built.Patterns);
        Assert.Equal(4, built.WholeFileLineCounts["App/a.cs"]);
    }

    [Fact]
    public void BuildPatternsForFiles_RangeInAFileWithABackslashInItsName_BuildsARangePattern()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a path separator on Windows");
        _ = _repo.WriteFile("App\\a.cs", Text);
        ChangedLines changed = Changed("App\\a.cs", new ChangedFileLines(WholeFile: false, [new ChangedLineRange(2, 3)]));

        StrykerPairRun.MutatePatterns built = StrykerPairRun.BuildPatternsForFiles("App", ["App/a.cs"], changed, _repo.Path);

        string pattern = Assert.Single(built.Patterns);
        Assert.StartsWith("**/a.cs{", pattern, StringComparison.Ordinal);
        Assert.Empty(built.WholeFileLineCounts);
    }

    [Fact]
    public void BuildPatternsForFiles_ControlWithASlashPath_StillWorks()
    {
        _ = _repo.WriteFile("App/a.cs", Text);
        ChangedLines whole = Changed("App/a.cs", new ChangedFileLines(WholeFile: true, []));
        ChangedLines partial = Changed("App/a.cs", new ChangedFileLines(WholeFile: false, [new ChangedLineRange(2, 3)]));

        StrykerPairRun.MutatePatterns wholeBuilt = StrykerPairRun.BuildPatternsForFiles("App", ["App/a.cs"], whole, _repo.Path);
        StrykerPairRun.MutatePatterns partialBuilt = StrykerPairRun.BuildPatternsForFiles("App", ["App/a.cs"], partial, _repo.Path);

        Assert.Equal(["**/a.cs"], wholeBuilt.Patterns);
        Assert.Equal(4, wholeBuilt.WholeFileLineCounts["App/a.cs"]);
        Assert.StartsWith("**/a.cs{", Assert.Single(partialBuilt.Patterns), StringComparison.Ordinal);
    }
}
