using System.Diagnostics;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1317: <see cref="TrustRoots.RefuseUnusableChildHome"/> reads the home in the child's own environment and refuses an unset,
/// empty, relative or missing one; an existing absolute directory passes. The check takes a ProcessStartInfo, a type the small
/// tier bans, so the rows live here; no process starts.
/// </summary>
public sealed class RefuseUnusableChildHomeTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-child-home-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static string HomeVariable => OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME";

    // A start info whose environment holds only the given home (null: no home variable at all).
    private static ProcessStartInfo ChildWithHome(string? home)
    {
        ProcessStartInfo startInfo = new("dotnet") { UseShellExecute = false };
        startInfo.Environment.Clear();
        if (home is not null)
        {
            startInfo.Environment[HomeVariable] = home;
        }

        return startInfo;
    }

    private static string Refusal(string? home)
        => Assert.Throws<TrustFailureException>(() => TrustRoots.RefuseUnusableChildHome(ChildWithHome(home))).Message;

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AnUnsetOrEmptyHome_IsRefusedAsNotSet(string? home)
        => Assert.Equal($"{HomeVariable} is not set for the child dotnet; the trust layer refuses to start a dotnet that would create it", Refusal(home));

    [Theory]
    [InlineData("home")]
    [InlineData("./home")]
    [InlineData("../home")]
    public void ARelativeHome_IsRefusedAsNotAbsolute(string home)
        => Assert.Equal($"{HomeVariable} '{home}' is not an absolute path; the trust layer cannot verify it exists for the child dotnet", Refusal(home));

    [Fact]
    public void AnAbsoluteHomeThatDoesNotExist_IsRefusedAsMissing()
    {
        string missing = Path.Combine(_directory, "no-such-home");

        Assert.Equal($"{HomeVariable} '{missing}' does not exist; the trust layer refuses to start a child dotnet that would create it", Refusal(missing));
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void AnAbsoluteHomeThatIsAFile_IsRefusedAsMissing()
    {
        string file = Path.Combine(_directory, "home-file");
        File.WriteAllText(file, "x");

        Assert.Equal($"{HomeVariable} '{file}' does not exist; the trust layer refuses to start a child dotnet that would create it", Refusal(file));
    }

    [Fact]
    public void AnExistingAbsoluteHome_IsAccepted()
        => Assert.Null(Record.Exception(() => TrustRoots.RefuseUnusableChildHome(ChildWithHome(_directory))));
}
