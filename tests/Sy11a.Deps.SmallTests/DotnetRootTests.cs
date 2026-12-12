using System.Runtime.InteropServices;
using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The root of the dotnet that runs the tool (0011 R-060): three directories above the runtime directory of this process
/// (<c>.../shared/Microsoft.NETCore.App/&lt;version&gt;/</c>), never searched for. These tests run on the runtime that
/// hosts them and so assert only the relation to <see cref="RuntimeEnvironment.GetRuntimeDirectory"/>, not a path.
/// </summary>
public sealed class DotnetRootTests
{
    private static string Trimmed(string path) => path.TrimEnd('/', '\\');

    [Fact]
    public void The_root_is_three_levels_above_the_runtime_directory()
    {
        string runtime = Trimmed(RuntimeEnvironment.GetRuntimeDirectory());
        string expected = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(runtime)))!;

        string root = DotnetRoot.Resolve();

        Assert.Equal(expected, root);
    }

    [Fact]
    public void The_runtime_directory_sits_under_shared_and_the_framework_name_below_the_root()
    {
        string root = DotnetRoot.Resolve();
        string runtime = Trimmed(RuntimeEnvironment.GetRuntimeDirectory());

        Assert.StartsWith(root + Path.DirectorySeparatorChar, runtime, StringComparison.Ordinal);
        Assert.Equal("Microsoft.NETCore.App", Path.GetFileName(Path.GetDirectoryName(runtime)));
        Assert.Equal("shared", Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(runtime))));
    }

    [Fact]
    public void The_resolved_root_holds_the_dotnet_executable()
    {
        string root = DotnetRoot.Resolve();

        Assert.True(File.Exists(DotnetRoot.Executable(root)), DotnetRoot.Executable(root));
    }

    [Fact]
    public void The_executable_is_dotnet_by_full_path_inside_the_root()
    {
        string root = Path.Combine(Path.GetTempPath(), "some-root");

        string executable = DotnetRoot.Executable(root);

        Assert.Equal(root, Path.GetDirectoryName(executable));
        Assert.Equal(OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet", Path.GetFileName(executable));
    }
}
