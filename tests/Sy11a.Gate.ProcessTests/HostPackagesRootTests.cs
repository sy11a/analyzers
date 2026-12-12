using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;
using Sy11a.Gate.Tests;

namespace Sy11a.Gate.ProcessTests;

// `HostPackagesRoot` runs the real `dotnet nuget locals global-packages --list`; NUGET_PACKAGES picks the folder it reports.
[SupportedOSPlatform("linux")]
[Collection(ProcessStateGroup.Name)]
public sealed class HostPackagesRootTests : IDisposable
{
    private const string Variable = "NUGET_PACKAGES";
    private const string HomeVariable = "HOME";

    private readonly TempDirectory _temp = new();
    private readonly string? _original = Environment.GetEnvironmentVariable(Variable);
    private readonly string? _originalHome = Environment.GetEnvironmentVariable(HomeVariable);
    private readonly string _originalDirectory = Environment.CurrentDirectory;

    public void Dispose()
    {
        Environment.CurrentDirectory = _originalDirectory;
        Environment.SetEnvironmentVariable(HomeVariable, _originalHome);
        Environment.SetEnvironmentVariable(Variable, _original);
        _temp.Dispose();
    }

    [Fact]
    public async Task ResolveAsync_ReturnsThePathNuGetPrintsForAnExistingPackagesFolderAsync()
    {
        string packages = _temp.Combine("packages");
        _ = Directory.CreateDirectory(packages);
        Environment.SetEnvironmentVariable(Variable, packages);

        string? resolved = await HostPackagesRoot.ResolveAsync(DotnetHost.Resolve(), TestContext.Current.CancellationToken);

        Assert.Equal(packages, resolved);
    }

    [Fact]
    public async Task ResolveAsync_IgnoresTheNuGetConfigOfTheCurrentDirectoryAsync()
    {
        string chosen = Path.Combine("/tmp", "sy11a-test-" + Guid.NewGuid().ToString("N"), "packages");
        _ = _temp.WriteFile(
            "nuget.config",
            $"<configuration><config><add key=\"globalPackagesFolder\" value=\"{chosen}\" /></config></configuration>");
        Environment.SetEnvironmentVariable(Variable, value: null);
        Environment.CurrentDirectory = _temp.Path;

        string? resolved = await HostPackagesRoot.ResolveAsync(DotnetHost.Resolve(), TestContext.Current.CancellationToken);

        Assert.False(string.Equals(chosen, resolved, StringComparison.Ordinal), "the repository nuget.config chose the packages folder");
    }

    [Fact]
    public async Task ResolveAsync_ReturnsNullWhenTheCommandFailsAsync()
    {
        // An invalid user-level NuGet.Config makes `dotnet nuget locals` exit with 1.
        _ = _temp.WriteFile(".nuget/NuGet/NuGet.Config", "<configuration><bad");
        Environment.SetEnvironmentVariable(Variable, value: null);
        Environment.SetEnvironmentVariable(HomeVariable, _temp.Path);

        string? resolved = await HostPackagesRoot.ResolveAsync(DotnetHost.Resolve(), TestContext.Current.CancellationToken);

        Assert.Null(resolved);
    }

    [Fact]
    public async Task ResolveAsync_ThrowsForAnAlreadyCancelledTokenAsync()
    {
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await HostPackagesRoot.ResolveAsync(DotnetHost.Resolve(), cancellation.Token));
    }
}
