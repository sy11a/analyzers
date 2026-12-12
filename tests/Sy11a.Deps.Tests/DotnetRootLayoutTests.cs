using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Tests;

/// <summary>
/// <c>DotnetRoot.ResolveFrom</c> (0011 R-060): a runtime directory is accepted only as
/// <c>&lt;root&gt;/shared/Microsoft.NETCore.App/&lt;version&gt;</c> with the <c>dotnet</c> executable in the root; any other
/// layout (a self-contained or NativeAOT build) is <see cref="PlatformUnreadableException"/>, never a guessed root.
/// </summary>
public sealed class DotnetRootLayoutTests
{
    private static string Layout(TempRepository directory, string shared = "shared", string framework = "Microsoft.NETCore.App", bool executable = true)
    {
        string root = Path.Combine(directory.SideDirectory, "root");
        string runtime = Path.Combine(root, shared, framework, "10.0.6");
        _ = Directory.CreateDirectory(runtime);
        if (executable)
        {
            File.WriteAllText(DotnetRoot.Executable(root), string.Empty);
        }

        return runtime;
    }

    [Fact]
    public void The_standard_layout_resolves_to_the_root()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string runtime = Layout(directory);

        string root = DotnetRoot.ResolveFrom(runtime);

        Assert.Equal(Path.Combine(directory.SideDirectory, "root"), root);
    }

    [Fact]
    public void A_trailing_separator_on_the_runtime_directory_changes_nothing()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string runtime = Layout(directory) + Path.DirectorySeparatorChar;

        string root = DotnetRoot.ResolveFrom(runtime);

        Assert.Equal(Path.Combine(directory.SideDirectory, "root"), root);
    }

    [Fact]
    public void A_parent_that_is_not_Microsoft_NETCore_App_is_refused()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string runtime = Layout(directory, framework: "Other.App");

        PlatformUnreadableException error = Assert.Throws<PlatformUnreadableException>(() => DotnetRoot.ResolveFrom(runtime));

        Assert.Equal($"the runtime directory does not sit under a directory named 'Microsoft.NETCore.App': '{runtime}'", error.Message);
    }

    [Fact]
    public void A_framework_name_of_another_case_is_refused()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string runtime = Layout(directory, framework: "microsoft.netcore.app");

        _ = Assert.Throws<PlatformUnreadableException>(() => DotnetRoot.ResolveFrom(runtime));
    }

    [Fact]
    public void A_grandparent_that_is_not_shared_is_refused()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string runtime = Layout(directory, shared: "packs");

        PlatformUnreadableException error = Assert.Throws<PlatformUnreadableException>(() => DotnetRoot.ResolveFrom(runtime));

        Assert.Equal($"the runtime directory does not sit under a directory named 'shared': '{runtime}'", error.Message);
    }

    [Fact]
    public void A_root_without_the_dotnet_executable_is_refused()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        string runtime = Layout(directory, executable: false);

        PlatformUnreadableException error = Assert.Throws<PlatformUnreadableException>(() => DotnetRoot.ResolveFrom(runtime));

        Assert.Equal($"holds no dotnet executable: '{Path.Combine(directory.SideDirectory, "root")}'", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("10.0.6")]
    public void A_directory_too_shallow_to_have_a_root_is_refused(string runtime)
        => _ = Assert.Throws<PlatformUnreadableException>(() => DotnetRoot.ResolveFrom(runtime));
}
