using System.Reflection;
using Sy11a.Lint.Tests;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The tool of the test project, packed once into a temp feed and installed into a temp folder, the way a consumer gets it
/// (see <see cref="PackedToolInstall"/>). Linked into the test projects that test a packed tool: each names its package and
/// command in the <c>PackedToolPackage</c> and <c>PackedToolCommand</c> assembly metadata of its project file.
/// </summary>
public sealed class PackedTool : IAsyncLifetime
{
    private PackedToolInstall? _install;

    public string PackagePath => _install!.PackagePath;

    public async ValueTask InitializeAsync()
    {
        Assembly testAssembly = Assembly.GetEntryAssembly()!;
        _install = await PackedToolInstall.CreateAsync(Metadata(testAssembly, "PackedToolPackage"), Metadata(testAssembly, "PackedToolCommand"), testAssembly, TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        _install?.Dispose();
        return ValueTask.CompletedTask;
    }

    internal static string FindRepositoryRoot() => RepositoryRoot.Find();

    /// <summary>
    /// The installed tool's command, run with <see cref="CommandRunner.RunAsync"/>.
    /// </summary>
    internal string Executable => _install!.Executable;

    private static string Metadata(Assembly assembly, string key)
        => assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;
}
