using System.Globalization;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// Two sweeps of the same temp directory at once (#1246 m5): two runs that start together both sweep the leftovers of a
/// killed run. Whatever their interleaving, neither throws, neither reports a problem (an entry the other sweep removed
/// first is gone, which is a success), every stale work root is gone, and the live work root and the run's own temp
/// root are untouched. The rows are in the class of the other sweep rows, so they never run beside a row that replaces
/// the sweep's stat read.
/// </summary>
public sealed partial class BaseTreeSweepTests
{
    // A stale work root of a killed run that git does not know (its registration is gone): a nested tree of files and
    // directories, its work root last written `age` ago.
    private string PlantUnregisteredLeftover(char digit, TimeSpan age)
    {
        string workRoot = Path.Combine(Temp, "sy11a-test-" + new string(digit, 32), "vacuity-" + new string(digit, 12));
        string tree = Path.Combine(workRoot, "tree");
        for (int branch = 0; branch < 4; branch++)
        {
            string branchDirectory = Path.Combine(tree, string.Create(CultureInfo.InvariantCulture, $"b{branch}"));
            string deepest = Path.Combine(branchDirectory, "c", "d", "e");
            _ = Directory.CreateDirectory(deepest);
            for (int file = 0; file < 8; file++)
            {
                File.WriteAllText(Path.Combine(deepest, string.Create(CultureInfo.InvariantCulture, $"f{file}")), "x");
                File.WriteAllText(Path.Combine(branchDirectory, string.Create(CultureInfo.InvariantCulture, $"g{file}")), "y");
            }
        }

        Directory.SetLastWriteTimeUtc(workRoot, DateTime.UtcNow - age);
        return workRoot;
    }

    [Fact]
    public async Task TwoSweepsAtOnce_RemoveEveryStaleTreeOnceAndTouchNoLiveTreeAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        _ = await InitAsync();
        List<string> stale = [.. "1234567".Select(digit => PlantUnregisteredLeftover(digit, _oldAge))];
        string live = PlantUnregisteredLeftover('9', TimeSpan.FromMinutes(30));
        string ownMarker = Path.Combine(OwnTempRoot, "own.txt");
        await File.WriteAllTextAsync(ownMarker, "own", cancellationToken);
        DateTime now = DateTime.UtcNow;

        Task<IReadOnlyList<string>> first = Task.Run(async () => await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, now, cancellationToken), cancellationToken);
        Task<IReadOnlyList<string>> second = Task.Run(async () => await BaseTreeSweep.RunAsync(Repository, OwnTempRoot, BaseTreeSweep.DefaultAge, now, cancellationToken), cancellationToken);
        IReadOnlyList<string>[] problems = await Task.WhenAll(first, second).WaitAsync(cancellationToken);

        Assert.All(problems, sweep => Assert.Empty(sweep));
        Assert.All(stale, workRoot => Assert.False(Directory.Exists(Path.GetDirectoryName(workRoot))));
        Assert.Equal(4, Directory.GetDirectories(Path.Combine(live, "tree")).Length);
        Assert.Equal(64, Directory.GetFiles(Path.Combine(live, "tree"), "*", SearchOption.AllDirectories).Length);
        Assert.Equal("own", await File.ReadAllTextAsync(ownMarker, cancellationToken));
    }
}
