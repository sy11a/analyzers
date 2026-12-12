using System.Runtime.Versioning;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The install under a home that is not an absolute path (#1094, the #972 review's minor 1): the cache root cannot be computed
/// (<see cref="Sy11a.Gate.ToolCacheRootException"/>), and <see cref="JscpdInstaller.EnsureInstalledAsync"/> answers its own
/// failure shape - <see cref="JscpdInstallResult.Fail"/>, which the caller reports as the SY-JSCPD tool problem, exit 2 - and
/// never an exception out of the install. Reverting the catch lets the exception escape and the row errors. Nothing is
/// created: the cache root is refused before any directory or download. <c>HOME</c> and <c>XDG_CACHE_HOME</c> are process wide
/// and are put back.
/// </summary>
/// <remarks>
/// This row lives in the large tier, not in Sy11a.Arch.SmallTests: it changes the environment of the test process, and the
/// small tier bans the process-global state (R-023, RS0030: "Small tests must not touch process-global state"). A test that
/// changes <c>HOME</c> is a large test.
/// </remarks>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class JscpdInstallerCacheRootTests : IDisposable
{
    private readonly string? _home = Environment.GetEnvironmentVariable("HOME");

    private readonly string? _xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");

    private readonly string _previousDirectory = Directory.GetCurrentDirectory();

    private readonly string _scratch = Directory.CreateTempSubdirectory("sy11a-arch-cacheroot-").FullName;

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_previousDirectory);
        Environment.SetEnvironmentVariable("HOME", _home);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", _xdg);
        Directory.Delete(_scratch, recursive: true);
    }

    [Fact]
    public async Task An_install_under_a_HOME_that_is_not_an_absolute_path_answers_Fail_naming_the_computed_homeAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "HOME is the Unix variable.");
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", value: null);
        Environment.SetEnvironmentVariable("HOME", "relative/home");

        // The home .NET computes for that HOME: the empty string when the HOME names no existing directory (the relative
        // one below), the value itself when it does. The guard refuses the COMPUTED home, so the row names that one - the
        // raw variable is not what the guard sees.
        string computed = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // The scratch directory is the current directory for the install: a relative cache root would be written under it,
        // and the row looks for that directory afterwards.
        Directory.SetCurrentDirectory(_scratch);

        JscpdInstallResult result = await JscpdInstaller.EnsureInstalledAsync(JscpdPolicy.Platforms[0], TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(string.Empty, result.ExecutablePath);
        Assert.Null(result.Platform);
        Assert.False(Path.IsPathRooted(computed), "the premise of the row: the computed home is not an absolute path");
        Assert.Contains("'" + computed + "'", result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains("not an absolute path", result.FailureMessage, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_scratch, ".cache")), "the install created a cache root under the relative home");
    }
}
