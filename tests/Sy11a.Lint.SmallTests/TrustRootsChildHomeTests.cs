using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1317: the SDK 11 dotnet creates a home it is not given and exits 0, so <see cref="TrustRoots.RunDotnetAsync"/> refuses to
/// start a trust-layer dotnet whose environment has no home at all. The refusal comes before the start, so the dotnet path
/// here names no file: without the refusal the run would fail to start it with another message.
/// </summary>
public sealed class TrustRootsChildHomeTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    private static string HomeVariable => OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME";

    [Fact]
    public async Task AChildEnvironmentWithoutAHome_IsASyTrustRefusalBeforeAnyDotnetStartsAsync()
    {
        string dotnet = _directory.Combine("no-such-dotnet");

        TrustFailureException refusal = await Assert.ThrowsAsync<TrustFailureException>(
            async () => await TrustRoots.RunDotnetAsync(_directory.Path, HomeVariable, dotnet, TestContext.Current.CancellationToken, "--version"));

        Assert.Equal(
            $"{HomeVariable} is not set for the child dotnet; the trust layer refuses to start a dotnet that would create it",
            refusal.Message);
        Assert.Null(refusal.InnerException);
    }
}
