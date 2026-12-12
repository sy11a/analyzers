using System.Runtime.Versioning;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The repository pin (#1419) with a git probe that refuses (no trusted git on the <c>PATH</c>): the listing answers the
/// refusal, the pin is taken with its Failure set (SY-SANDBOX, "cannot be pinned"), and such a pin refuses every Ok batch
/// while a failed batch still passes through. The <c>PATH</c> is process wide: the class runs in the non-parallel environment
/// collection and puts it back.
/// </summary>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class RepositoryPinRefusedGitTests : IDisposable
{
    private const string NotFound = "git was not found on an absolute PATH entry outside the repository";

    private readonly string? _path = Environment.GetEnvironmentVariable("PATH");

    private readonly TempDirectory _temp = new();

    public RepositoryPinRefusedGitTests()
    {
        // No git on any PATH entry: the probe cannot start one.
        Environment.SetEnvironmentVariable("PATH", Directory.CreateDirectory(_temp.Combine("empty-bin")).FullName);
        _ = _temp.WriteFile("repo/a.txt", "a\n");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PATH", _path);
        _temp.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Repository => _temp.Combine("repo");

    [Fact]
    public async Task APinThatCouldNotBeTaken_RefusesAnOkBatchAndPassesAFailedOneAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the PATH lookup of git is the Unix one");
        LoadBatchOutcome failed = LoadBatchOutcome.Of(new LoadOutcome.Failed("the load failed"));

        _ = await RepositoryPinRefusal.AssertNotPinnedAsync(Repository, NotFound, Token);
        RepositoryPin pin = await RepositoryPin.TakeAsync(Repository, Token);

        Assert.Same(failed, pin.Check(failed, Token));
    }
}
