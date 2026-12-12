using System.Runtime.Versioning;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

/// <summary>
/// A git probe that refuses fails closed (#1219 item 5, N13 slice A): with no git on the <c>PATH</c> the repository root of a
/// target inside a checkout cannot be verified, so the resolver answers the probe's refusal instead of auditing the lexical
/// root, and <c>debt</c> exits 2 naming it. The <c>PATH</c> and the console are process wide and are put back.
/// </summary>
/// <remarks>
/// This row lives in the large tier: it changes the <c>PATH</c> of the test process, which the small tier bans (R-023).
/// </remarks>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class RefusedGitProbeTests : IDisposable
{
    private const string NotFound = "git was not found on an absolute PATH entry outside the repository";

    private readonly string? _path = Environment.GetEnvironmentVariable("PATH");

    private readonly TempDirectory _temp = new();

    public RefusedGitProbeTests()
    {
        // No git on any PATH entry: the probe cannot start one.
        Environment.SetEnvironmentVariable("PATH", _temp.Combine("empty-bin"));
        _ = Directory.CreateDirectory(_temp.Combine("empty-bin"));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PATH", _path);
        _temp.Dispose();
    }

    // A repository root (a .git directory) holding a solution file.
    private string Solution()
    {
        _ = Directory.CreateDirectory(_temp.Combine("repo", ".git"));
        return _temp.WriteFile(Path.Combine("repo", "App.slnx"), "<Solution />");
    }

    [Fact]
    public void ResolveForTarget_WithARefusedGitProbe_RefusesInsteadOfFallingBackToTheLexicalRoot()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the PATH lookup of git is the Unix one");

        bool resolved = RepositoryRoot.ResolveForTarget(Solution()).TryResolve(out string? root, out string? refusal);

        Assert.False(resolved);
        Assert.Null(root);
        Assert.Contains("cannot be verified", refusal, StringComparison.Ordinal);
        Assert.Contains(NotFound, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveForTarget_WithATargetOutsideAnyCheckout_StillResolvesWithoutAskingGit()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the PATH lookup of git is the Unix one");
        string solution = _temp.WriteFile(Path.Combine("plain", "App.slnx"), "<Solution />");

        bool resolved = RepositoryRoot.ResolveForTarget(solution).TryResolve(out string? root, out _);

        Assert.True(resolved);
        Assert.NotNull(root);
    }

    [Fact]
    public async Task Debt_WithARefusedGitProbe_ExitsTwoNamingTheRefusalAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the PATH lookup of git is the Unix one");
        string solution = Solution();
        using ConsoleCapture console = new();

        int exitCode = await DebtCommand.RunAsync([solution], addNew: false, TestContext.Current.CancellationToken);

        Assert.Equal(2, exitCode);
        Assert.Contains("sy11a-arch: ", console.Error, StringComparison.Ordinal);
        Assert.Contains(NotFound, console.Error, StringComparison.Ordinal);
    }
}
