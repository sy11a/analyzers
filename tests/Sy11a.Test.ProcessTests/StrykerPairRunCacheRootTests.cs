using System.Runtime.Versioning;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// The Stryker install under a home that is not an absolute path (#1094, the #972 review's minor 1):
/// <c>StrykerInstaller.CreateDefault()</c> cannot compute its cache root (<see cref="Sy11a.Gate.ToolCacheRootException"/>),
/// and <see cref="StrykerPairRun.EnsureStrykerAsync"/> answers the tool's own failure shape - the
/// <c>sy11a-test: could not install Stryker:</c> stderr line and null, which the caller turns into exit 2 - and never an
/// exception out of the run. <c>CreateDefault()</c> sits INSIDE the try for exactly this: moving it out, or dropping the
/// catch, lets the exception escape and the row errors. <c>HOME</c> and <c>XDG_CACHE_HOME</c> are process wide and are put
/// back.
/// </summary>
/// <remarks>
/// This row lives in the large tier, not in Sy11a.Test.Tests: it changes the environment of the test process, and the small
/// tier bans the process-global state (R-023, RS0030: "Small tests must not touch process-global state"). A test that
/// changes <c>HOME</c> is a large test.
/// </remarks>
[Collection(EnvironmentCollection.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class StrykerPairRunCacheRootTests : IDisposable
{
    private readonly string? _home = Environment.GetEnvironmentVariable("HOME");

    private readonly string? _xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("HOME", _home);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", _xdg);
    }

    [Theory]
    [InlineData("relative/home")]
    [InlineData(".")]
    public async Task A_HOME_that_is_not_an_absolute_path_answers_null_with_the_stderr_line_naming_the_computed_homeAsync(string home)
    {
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", value: null);
        Environment.SetEnvironmentVariable("HOME", home);

        // The home .NET computes for that HOME: the empty string when the HOME names no existing directory (the relative
        // one), the value itself when it does (the current directory). The guard refuses the COMPUTED home, so the row
        // names that one - the raw variable is not what the guard sees.
        string computed = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        TextWriter originalError = Console.Error;
        await using StringWriter captured = new();
        Console.SetError(captured);
        MutateCommand.StrykerInstall? install;
        try
        {
            install = await StrykerPairRun.EnsureStrykerAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            Console.SetError(originalError);
        }

        Assert.Null(install);
        string error = captured.ToString();
        Assert.Contains("sy11a-test: could not install Stryker: ", error, StringComparison.Ordinal);
        Assert.False(Path.IsPathRooted(computed), "the premise of the row: the computed home is not an absolute path");
        Assert.Contains("'" + computed + "'", error, StringComparison.Ordinal);
        Assert.Contains("not an absolute path", error, StringComparison.Ordinal);
    }
}
