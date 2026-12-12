using System.Runtime.Versioning;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// The sandbox of the vacuity step's base run (#1219): the run's repository root is the base tree under the temp root,
/// and the real checkout stays the root whose PATH entries the bwrap resolution skips. A bwrap committed in the checkout
/// and reached through its PATH entry (a direnv <c>&lt;checkout&gt;/bin</c>) is never the base run's sandbox. The
/// ownership seam answers the plant as root-owned, so the row pins the PATH rule and nothing else. The PATH, the current
/// directory and the seam are process wide and are put back.
/// </summary>
[Collection(EnvironmentCollection.Name)]
[SupportedOSPlatform("linux")]
public sealed class VacuityRunProgramTrustTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private readonly string? _hostPath = Environment.GetEnvironmentVariable("PATH");

    private readonly string _currentDirectory = Directory.GetCurrentDirectory();

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_currentDirectory);
        Environment.SetEnvironmentVariable("PATH", _hostPath);
        OwnershipReadSeam.Reset();
        _temp.Dispose();
    }

    [Fact]
    public async Task TheBaseRunsSandboxIsNeverABwrapOfTheRealCheckoutsPathEntryAsync()
    {
        string checkout = Directory.CreateDirectory(_temp.Combine("checkout")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(checkout, ".git"));
        string checkoutBin = Directory.CreateDirectory(Path.Combine(checkout, "bin")).FullName;
        string planted = Path.Combine(checkoutBin, "bwrap");
        await File.WriteAllTextAsync(planted, "#!/bin/sh\nexit 0\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(planted, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string treeRoot = Directory.CreateDirectory(_temp.Combine("vacuity-tree")).FullName;
        // The current directory is the tree, not an ancestor of the checkout: an entry at or below the current
        // directory is dropped by that rule alone, and the row pins the trust root's rule.
        Directory.SetCurrentDirectory(treeRoot);
        Environment.SetEnvironmentVariable("PATH", checkoutBin + Path.PathSeparator + _hostPath);
        OwnershipReadSeam.Set(_ => (Uid: 0u, Mode: 0u));
        TestProject project = new(
            "Foo.Tests",
            Path.Combine(checkout, "tests", "Foo.Tests", "Foo.Tests.csproj"),
            "tests/Foo.Tests/Foo.Tests.csproj",
            Path.Combine(checkout, "tests", "Foo.Tests", "bin", "Foo.Tests.dll"),
            new TestTierLimit("small", 5, "5m"));

        TestRunRequest request = VacuityStep.RunRequest(treeRoot, project, ["Foo.Tests.Rows"], 1, "/usr/share/dotnet/dotnet", checkout);
        TestStartPlan plan = TestProcessRunner.Plan(request);

        Assert.Equal(treeRoot, request.RepositoryRoot);
        Assert.NotEqual(planted, plan.FileName, StringComparer.Ordinal);
    }

    [Fact]
    public async Task TheBaseRunsSandboxIsNeverABwrapOfTheBaseTreesOwnPathEntryAsync()
    {
        string checkout = Directory.CreateDirectory(_temp.Combine("checkout")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(checkout, ".git"));
        string treeRoot = Directory.CreateDirectory(_temp.Combine("vacuity-tree")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(treeRoot, ".git"));
        string treeBin = Directory.CreateDirectory(Path.Combine(treeRoot, "bin")).FullName;
        string planted = Path.Combine(treeBin, "bwrap");
        await File.WriteAllTextAsync(planted, "#!/bin/sh\nexit 0\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(planted, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        // The current directory is a third place, so neither the current-directory rule nor the checkout's entries
        // drop the tree's entry: only the tree being an excluded root does.
        Directory.SetCurrentDirectory(Directory.CreateDirectory(_temp.Combine("elsewhere")).FullName);
        Environment.SetEnvironmentVariable("PATH", treeBin + Path.PathSeparator + _hostPath);
        OwnershipReadSeam.Set(_ => (Uid: 0u, Mode: 0u));
        TestProject project = new(
            "Foo.Tests",
            Path.Combine(checkout, "tests", "Foo.Tests", "Foo.Tests.csproj"),
            "tests/Foo.Tests/Foo.Tests.csproj",
            Path.Combine(checkout, "tests", "Foo.Tests", "bin", "Foo.Tests.dll"),
            new TestTierLimit("small", 5, "5m"));

        TestRunRequest request = VacuityStep.RunRequest(treeRoot, project, ["Foo.Tests.Rows"], 1, "/usr/share/dotnet/dotnet", checkout);
        TestStartPlan plan = TestProcessRunner.Plan(request);

        Assert.NotEqual(planted, plan.FileName, StringComparer.Ordinal);
    }
}
