using Sy11a.Gate.Affected;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

[Collection(ConsoleCollection.Name)]
public sealed class MutateCommandTests
{
    private static TestProject ProjectOfTier(string tier)
    {
        Assert.True(TierLimits.TryGet(tier, out TestTierLimit limit));
        return new TestProject("Lib.Tests", "/repo/src/Lib.Tests/Lib.Tests.csproj", "src/Lib.Tests/Lib.Tests.csproj", "/x.dll", limit);
    }

    private static ChangedLines Changed(params (string Path, ChangedFileLines Lines)[] files)
        => NoRepositoryRoot.Of(files);

    private static ChangedFileLines Partial(params (int Start, int End)[] ranges)
        => new(WholeFile: false, [.. ranges.Select(r => new ChangedLineRange(r.Start, r.End))]);

    private static readonly IReadOnlyDictionary<string, int> _noLineCounts = new Dictionary<string, int>(StringComparer.Ordinal);

    [Theory]
    [InlineData("small", 19)]
    [InlineData("medium", 37)]
    public void ComputeHardBound_IsTheBasePlusTheTierLimitPerChangedLine(string tier, int minutes)
    {
        ChangedLines changed = Changed(("src/Lib/A.cs", Partial((10, 12), (20, 20))));

        TimeSpan bound = MutateCommand.ComputeHardBound(ProjectOfTier(tier), ["src/Lib/A.cs"], changed, _noLineCounts);

        Assert.Equal(TimeSpan.FromMinutes(minutes), bound);
    }

    [Fact]
    public void ComputeHardBound_WholeFile_UsesTheFilesLineCount()
    {
        ChangedLines changed = Changed(("src/Lib/A.cs", new ChangedFileLines(WholeFile: true, [])));
        Dictionary<string, int> lineCounts = new(StringComparer.Ordinal) { ["src/Lib/A.cs"] = 100 };

        TimeSpan bound = MutateCommand.ComputeHardBound(ProjectOfTier("small"), ["src/Lib/A.cs"], changed, lineCounts);

        Assert.Equal(TimeSpan.FromMinutes(115), bound);
    }

    // #317: the changed-file list comes from the normalised keys; the raw backslash key must not leak into the lookups.
    [Fact]
    public void ComputeHardBound_ForAFileGitKeysWithBackslashes_UsesTheNormalisedKeyAndTheFilesLines()
    {
        ChangedLines changed = Changed(("src/Lib/a\\b.cs", new ChangedFileLines(WholeFile: true, [])));
        string[] files = [.. changed.Files.Keys];
        Dictionary<string, int> lineCounts = new(StringComparer.Ordinal) { ["src/Lib/a/b.cs"] = 100 };

        TimeSpan bound = MutateCommand.ComputeHardBound(ProjectOfTier("small"), files, changed, lineCounts);

        Assert.Equal(["src/Lib/a/b.cs"], files);
        Assert.Equal(TimeSpan.FromMinutes(115), bound);
    }

    [Fact]
    public void ComputeHardBound_SumsEveryChangedFile()
    {
        ChangedLines changed = Changed(
            ("src/Lib/A.cs", Partial((1, 2))),
            ("src/Lib/B.cs", new ChangedFileLines(WholeFile: true, [])),
            ("src/Other/C.cs", Partial((1, 500))));
        Dictionary<string, int> lineCounts = new(StringComparer.Ordinal) { ["src/Lib/B.cs"] = 10 };

        TimeSpan bound = MutateCommand.ComputeHardBound(
            ProjectOfTier("medium"), ["src/Lib/A.cs", "src/Lib/B.cs"], changed, lineCounts);

        Assert.Equal(TimeSpan.FromMinutes(15 + (5.5 * 12)), bound);
    }

    [Theory]
    [InlineData("small", 1_000)]
    [InlineData("medium", 1_000)]
    public void ComputeHardBound_IsCappedAtTwoHours(string tier, int lines)
    {
        ChangedLines changed = Changed(("src/Lib/A.cs", Partial((1, lines))));

        TimeSpan bound = MutateCommand.ComputeHardBound(ProjectOfTier(tier), ["src/Lib/A.cs"], changed, _noLineCounts);

        Assert.Equal(TimeSpan.FromHours(2), bound);
    }

    [Fact]
    public void ComputeHardBound_ExactlyAtTheCap_IsNotReduced()
    {
        ChangedLines changed = Changed(("src/Lib/A.cs", Partial((1, 105))));

        TimeSpan bound = MutateCommand.ComputeHardBound(ProjectOfTier("small"), ["src/Lib/A.cs"], changed, _noLineCounts);

        Assert.Equal(TimeSpan.FromHours(2), bound);
    }

    [Fact]
    public void ComputeHardBound_NoChangedLines_IsTheBase()
    {
        TimeSpan bound = MutateCommand.ComputeHardBound(ProjectOfTier("small"), [], Changed(), _noLineCounts);

        Assert.Equal(TimeSpan.FromMinutes(15), bound);
        Assert.Equal(TestPolicy.MutateHangGuardBase, bound);
    }

    [Fact]
    public void MutateFileReadException_KeepsTheMessageAndTheCause()
    {
        IOException cause = new("denied");

        MutateFileReadException exception = new("could not read A.cs", cause);

        Assert.Equal("could not read A.cs", exception.Message);
        Assert.Same(cause, exception.InnerException);
    }
}
