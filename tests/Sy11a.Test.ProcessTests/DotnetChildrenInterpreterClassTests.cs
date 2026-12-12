using System.Diagnostics;
using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// #1042: the dotnet children of the test gate (the NuGet folder probe, the Stryker tool install
// and the Stryker run) must not inherit a loader, hook or profiler word planted in the parent's
// environment, and must keep the variables they set themselves. The tests read the child's start
// info, so no process starts. The process environment is global, so they share its collection.
[Collection(EnvironmentCollection.Name)]
public sealed class DotnetChildrenInterpreterClassTests : IDisposable
{
    private static readonly string[] _planted =
    [
        "DOTNET_STARTUP_HOOKS",
        "LD_PRELOAD",
        "CORECLR_PROFILER_PATH",
        "CORECLR_PROFILER_PATH_64",
        "CORECLR_ENABLE_PROFILING",
        "DOTNET_ADDITIONAL_DEPS",
    ];

    private readonly Dictionary<string, string?> _original = [with(global::System.StringComparer.Ordinal)];

    public DotnetChildrenInterpreterClassTests()
    {
        foreach (string name in _planted)
        {
            _original[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, "/tmp/planted-by-the-test");
        }
    }

    public void Dispose()
    {
        foreach (KeyValuePair<string, string?> entry in _original)
        {
            Environment.SetEnvironmentVariable(entry.Key, entry.Value);
        }
    }

    private static void AssertNonePlanted(ProcessStartInfo startInfo)
    {
        foreach (string name in _planted)
        {
            Assert.False(startInfo.Environment.ContainsKey(name), name + " reached the child");
        }
    }

    [Fact]
    public void NuGetPackagesResolver_CreateStartInfo_DoesNotHandThePlantedInterpreterClassToTheChild()
    {
        ProcessStartInfo? startInfo = HostPackagesRoot.CreateStartInfo(Path.GetTempPath());

        Assert.NotNull(startInfo);
        AssertNonePlanted(startInfo);
        Assert.Equal(["nuget", "locals", "global-packages", "--list"], startInfo.ArgumentList);
    }

    [Fact]
    public void StrykerInstaller_CreateToolInstallStartInfo_DoesNotHandThePlantedClassOnAndKeepsTheInstallsOwnVariables()
    {
        Dictionary<string, string> own = new(StringComparer.Ordinal) { ["NUGET_PACKAGES"] = "/own/packages", ["DOTNET_NOLOGO"] = "1" };

        ProcessStartInfo startInfo = StrykerInstaller.CreateToolInstallStartInfo(
            "/usr/bin/dotnet", ["tool", "install"], Path.GetTempPath(), own);

        AssertNonePlanted(startInfo);
        Assert.Equal("/own/packages", startInfo.Environment["NUGET_PACKAGES"]);
        Assert.Equal("1", startInfo.Environment["DOTNET_NOLOGO"]);
    }

    [Theory]
    [InlineData("medium")]
    [InlineData("small")]
    public void StrykerRunner_CreateStartInfo_DoesNotHandThePlantedClassOnAndKeepsTheMallocDefaults(string tier)
    {
        string directory = RunDirectory();
        StrykerRunRequest request = new(
            "/bin/sh", "/usr", ["-c", "true"], directory, directory, directory, tier, NuGetPackagesDirectory: null);

        ProcessStartInfo startInfo = StrykerRunner.CreateStartInfo(request, "/bin/sh");

        AssertNonePlanted(startInfo);
        Assert.Equal(OperatingSystem.IsLinux(), startInfo.Environment.ContainsKey("MALLOC_ARENA_MAX"));
        Assert.Equal(OperatingSystem.IsLinux(), startInfo.Environment.ContainsKey("MALLOC_MMAP_THRESHOLD_"));
    }

    // #1479: the Stryker run gets a stdin of its own (a pipe the runner closes right after the start), never the caller's
    // terminal or stdin, in the sandboxed tier and the plain one alike.
    [Theory]
    [InlineData("medium")]
    [InlineData("small")]
    public void StrykerRunner_CreateStartInfo_RedirectsTheStandardInputOfTheRun(string tier)
    {
        string directory = RunDirectory();
        StrykerRunRequest request = new(
            "/bin/sh", "/usr", ["-c", "true"], directory, directory, directory, tier, NuGetPackagesDirectory: null);

        ProcessStartInfo startInfo = StrykerRunner.CreateStartInfo(request, "/bin/sh");

        Assert.True(startInfo.RedirectStandardInput, "the " + tier + " tier's Stryker run inherits the caller's stdin");
    }

    // #1219: the Stryker run has a repository root, so it takes ApplyPath: the PATH loses the entry inside the checkout,
    // and the MSBuild redirections go in any case. Without ApplyPath the run inherits the process PATH whole.
    [Fact]
    public void StrykerRunner_CreateStartInfo_TakesTheFilteredPathOfItsRepositoryRootAndDropsTheMsbuildRedirections()
    {
        using TempDirectory temp = new();
        string checkout = Directory.CreateDirectory(temp.Combine("checkout")).FullName;
        _ = Directory.CreateDirectory(Path.Combine(checkout, ".git"));
        string checkoutBin = Directory.CreateDirectory(Path.Combine(checkout, "bin")).FullName;
        string[] redirections = ["msbuildextensionspath", "MSBUILDADDITIONALSDKRESOLVERSFOLDER", "MSBuildExtensionsPath64"];
        string? hostPath = Environment.GetEnvironmentVariable("PATH");
        Dictionary<string, string?> original = redirections.ToDictionary(name => name, name => Environment.GetEnvironmentVariable(name), StringComparer.Ordinal);
        try
        {
            Environment.SetEnvironmentVariable("PATH", checkoutBin + Path.PathSeparator + hostPath);
            foreach (string name in redirections)
            {
                Environment.SetEnvironmentVariable(name, "/tmp/planted-by-the-test");
            }

            StrykerRunRequest request = new(
                "/bin/sh", "/usr", ["-c", "true"], checkout, checkout, checkout, "medium", NuGetPackagesDirectory: null);

            ProcessStartInfo startInfo = StrykerRunner.CreateStartInfo(request, "/bin/sh");

            string[] entries = startInfo.Environment["PATH"]!.Split(Path.PathSeparator);
            Assert.DoesNotContain(checkoutBin, entries, StringComparer.Ordinal);
            Assert.All(redirections, name => Assert.False(startInfo.Environment.ContainsKey(name), name + " reached the child"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", hostPath);
            foreach (KeyValuePair<string, string?> entry in original)
            {
                Environment.SetEnvironmentVariable(entry.Key, entry.Value);
            }
        }
    }

    // #1246 slice D: the nuget-locals and the stryker-install children take the gate's environment allowlist, so the words
    // the interpreter strip never knew - the MSBuild redirections, DOTNET_ROOT - and a foreign PATH do not reach them, and
    // the allow-listed words (the packages folder, the proxy) still do.
    private static readonly string[] _redirections = ["MSBuildExtensionsPath", "MSBuildSDKsPath", "DOTNET_ROOT"];

    private const string FakeBin = "/tmp/fake-bin-planted-by-the-test";

    private static ProcessStartInfo NuGetChild() => HostPackagesRoot.CreateStartInfo(Path.GetTempPath(), "/opt/sy11a-dotnet/dotnet");

    private static ProcessStartInfo InstallChild()
    {
        Dictionary<string, string> none = [with(StringComparer.Ordinal)];
        return StrykerInstaller.CreateToolInstallStartInfo("/opt/sy11a-dotnet/dotnet", ["tool", "install"], Path.GetTempPath(), none);
    }

    public static TheoryData<string> Children
    {
        get
        {
            TheoryData<string> data = ["nuget-locals", "stryker-install"];
            return data;
        }
    }

    private static ProcessStartInfo Child(string kind) => kind is "nuget-locals" ? NuGetChild() : InstallChild();

    // Sets the variables of the process for the action and puts every one back, the unset ones unset.
    private static void WithHostVariables(IReadOnlyDictionary<string, string?> planted, Action action)
    {
        Dictionary<string, string?> original = planted.Keys.ToDictionary(name => name, name => Environment.GetEnvironmentVariable(name), StringComparer.Ordinal);
        try
        {
            foreach (KeyValuePair<string, string?> entry in planted)
            {
                Environment.SetEnvironmentVariable(entry.Key, entry.Value);
            }

            action();
        }
        finally
        {
            foreach (KeyValuePair<string, string?> entry in original)
            {
                Environment.SetEnvironmentVariable(entry.Key, entry.Value);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Children))]
    public void TheMsbuildRedirectionsAndDotnetRootOfTheHost_DoNotReachTheChild(string kind)
    {
        Dictionary<string, string?> planted = _redirections.ToDictionary(name => name, string? (_) => "/tmp/planted-by-the-test", StringComparer.Ordinal);
        ProcessStartInfo? startInfo = null;

        WithHostVariables(planted, () => startInfo = Child(kind));

        Assert.NotNull(startInfo);
        Assert.All(_redirections, name => Assert.False(startInfo.Environment.ContainsKey(name), name + " reached the " + kind + " child"));
    }

    [Theory]
    [MemberData(nameof(Children))]
    public void ThePathOfTheChild_IsTheAllowlistedOneWithTheDotnetDirectoryAndNoForeignHostEntry(string kind)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the system folders of the allowlisted PATH are the Linux ones");
        string? hostPath = Environment.GetEnvironmentVariable("PATH");
        Dictionary<string, string?> planted = new(StringComparer.Ordinal) { ["PATH"] = FakeBin + Path.PathSeparator + hostPath };
        ProcessStartInfo? startInfo = null;

        WithHostVariables(planted, () => startInfo = Child(kind));

        Assert.NotNull(startInfo);
        string[] entries = startInfo.Environment["PATH"]!.Split(Path.PathSeparator);
        Assert.DoesNotContain(FakeBin, entries, StringComparer.Ordinal);
        Assert.Equal("/opt/sy11a-dotnet", entries[0]);
        Assert.Equal(["/opt/sy11a-dotnet", "/usr/bin", "/bin"], entries);
    }

    [Theory]
    [MemberData(nameof(Children))]
    public void TheAllowListedVariablesOfTheHost_StillReachTheChild(string kind)
    {
        Dictionary<string, string?> planted = new(StringComparer.Ordinal)
        {
            ["NUGET_PACKAGES"] = "/host/packages",
            ["HTTPS_PROXY"] = "http://proxy.invalid:3128",
        };
        ProcessStartInfo? startInfo = null;

        WithHostVariables(planted, () => startInfo = Child(kind));

        Assert.NotNull(startInfo);
        Assert.Equal("/host/packages", startInfo.Environment["NUGET_PACKAGES"]);
        Assert.Equal("http://proxy.invalid:3128", startInfo.Environment["HTTPS_PROXY"]);
    }

    [Fact]
    public void StrykerInstaller_CreateToolInstallStartInfo_KeepsTheCallersWordsThatAreNotOnTheAllowlist()
    {
        Dictionary<string, string> own = new(StringComparer.Ordinal)
        {
            ["DOTNET_CLI_HOME"] = "/own/cli-home",
            ["NUGET_HTTP_CACHE_PATH"] = "/own/http-cache",
        };
        Dictionary<string, string?> planted = new(StringComparer.Ordinal) { ["DOTNET_CLI_HOME"] = "/host/cli-home" };
        ProcessStartInfo? startInfo = null;

        WithHostVariables(planted, () => startInfo = StrykerInstaller.CreateToolInstallStartInfo(
            "/opt/sy11a-dotnet/dotnet", ["tool", "install"], Path.GetTempPath(), own));

        Assert.NotNull(startInfo);
        Assert.Equal("/own/cli-home", startInfo.Environment["DOTNET_CLI_HOME"]);
        Assert.Equal("/own/http-cache", startInfo.Environment["NUGET_HTTP_CACHE_PATH"]);
    }

    // #1246 slice D m1: the NuGet home words are copied from the host after the allowlist, so the nuget-locals probe reports
    // the root the build uses; a word the host leaves unset or empty is absent, and the install's own entries still win.
    public static TheoryData<string, string> NuGetHomeChildren
    {
        get
        {
            TheoryData<string, string> data = [];
            foreach (string kind in new[] { "nuget-locals", "stryker-install" })
            {
                foreach (string name in new[] { "DOTNET_CLI_HOME", "NUGET_COMMON_APPLICATION_DATA", "XDG_DATA_HOME" })
                {
                    data.Add(kind, name);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(NuGetHomeChildren))]
    public void ANuGetHomeWordOfTheHost_ReachesTheChildWithTheHostValue(string kind, string name)
    {
        Dictionary<string, string?> planted = new(StringComparer.Ordinal) { [name] = "/host/nuget-home" };
        ProcessStartInfo? startInfo = null;

        WithHostVariables(planted, () => startInfo = Child(kind));

        Assert.NotNull(startInfo);
        Assert.Equal("/host/nuget-home", startInfo.Environment[name]);
    }

    [Theory]
    [InlineData("nuget-locals", "DOTNET_CLI_HOME", null)]
    [InlineData("nuget-locals", "NUGET_COMMON_APPLICATION_DATA", null)]
    [InlineData("nuget-locals", "XDG_DATA_HOME", null)]
    [InlineData("stryker-install", "DOTNET_CLI_HOME", null)]
    [InlineData("stryker-install", "NUGET_COMMON_APPLICATION_DATA", null)]
    [InlineData("stryker-install", "XDG_DATA_HOME", null)]
    [InlineData("nuget-locals", "DOTNET_CLI_HOME", "")]
    [InlineData("nuget-locals", "NUGET_COMMON_APPLICATION_DATA", "")]
    [InlineData("nuget-locals", "XDG_DATA_HOME", "")]
    [InlineData("stryker-install", "DOTNET_CLI_HOME", "")]
    [InlineData("stryker-install", "NUGET_COMMON_APPLICATION_DATA", "")]
    [InlineData("stryker-install", "XDG_DATA_HOME", "")]
    public void AnUnsetOrEmptyNuGetHomeWordOfTheHost_IsAbsentFromTheChild(string kind, string name, string? hostValue)
    {
        Dictionary<string, string?> planted = new(StringComparer.Ordinal) { [name] = hostValue };
        ProcessStartInfo? startInfo = null;

        WithHostVariables(planted, () => startInfo = Child(kind));

        Assert.NotNull(startInfo);
        Assert.False(startInfo.Environment.ContainsKey(name), name + " reached the " + kind + " child");
    }

    [Fact]
    public void StrykerInstaller_CreateToolInstallStartInfo_TheCallersNuGetHomeWordWinsOverTheHostOne()
    {
        Dictionary<string, string> own = new(StringComparer.Ordinal) { ["DOTNET_CLI_HOME"] = "/own/cli-home" };
        Dictionary<string, string?> planted = new(StringComparer.Ordinal)
        {
            ["DOTNET_CLI_HOME"] = "/host/cli-home",
            ["XDG_DATA_HOME"] = "/host/xdg",
        };
        ProcessStartInfo? startInfo = null;

        WithHostVariables(planted, () => startInfo = StrykerInstaller.CreateToolInstallStartInfo(
            "/opt/sy11a-dotnet/dotnet", ["tool", "install"], Path.GetTempPath(), own));

        Assert.NotNull(startInfo);
        Assert.Equal("/own/cli-home", startInfo.Environment["DOTNET_CLI_HOME"]);
        Assert.Equal("/host/xdg", startInfo.Environment["XDG_DATA_HOME"]);
    }

    // A run folder under TMPDIR, never TMPDIR itself: the small tier refuses to bind a TMPDIR the home tmpfs closes back
    // (#1485), and the runner always gets a folder of its own.
    private static string RunDirectory() => Path.Combine(Path.GetTempPath(), "sy11a-run-" + Guid.NewGuid().ToString("N"));
}
