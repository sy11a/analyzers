using System.Diagnostics;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The interpreter class (#1042): the names that make an interpreter load a module, a hook or an engine of the checkout.
/// The children that are not git (<see cref="GitEnvironment.ApplyEnvironment"/>, <see cref="GitEnvironment.ApplyPath"/>) take
/// the whole class; the git children (<see cref="GitEnvironment.Apply"/>, <see cref="GitEnvironment.ApplyAllowingFetch"/>)
/// keep #952's behaviour: the shell's half and the loader's half go, the other names of the class and the profiler family still reach them.
/// </summary>
public sealed class GitEnvironmentInterpreterClassTests
{
    private static readonly string _root = Path.Combine(Path.GetTempPath(), "sy11a-env-class-root");

    private const string ApplyName = nameof(GitEnvironment.Apply);
    private const string AllowingFetchName = nameof(GitEnvironment.ApplyAllowingFetch);
    private const string EnvironmentName = nameof(GitEnvironment.ApplyEnvironment);
    private const string PathName = nameof(GitEnvironment.ApplyPath);
    private const string StripName = nameof(GitEnvironment.StripInterpreter);

    // The names only the children that are not git lose.
    private static readonly string[] _interpreterNames =
    [
        "NODE_OPTIONS",
        "NODE_PATH",
        "CORECLR_PROFILER",
        "DOTNET_STARTUP_HOOKS",
        "DOTNET_ADDITIONAL_DEPS",
        "OPENSSL_CONF",
        "OPENSSL_ENGINES",
        "OPENSSL_MODULES",
        "CORECLR_ENABLE_PROFILING",
        "TAR_OPTIONS",
        "CORECLR_ENABLE_NOTIFICATION_PROFILERS",
        "DOTNET_SHARED_STORE",
        "DOTNET_ENABLE_PROFILING",
        "DOTNET_PROFILER",
        "DOTNET_ENABLE_NOTIFICATION_PROFILERS",
        "DOTNET_GCPath",
        "DOTNET_GCName",
        "DOTNET_JitName",
        "DOTNET_AltJitName",
        "DOTNET_DiagnosticPorts",
        "COMPlus_GCPath",
        "COMPlus_GCName",
        "COMPlus_JitName",
        "COMPlus_AltJitName",
        "COMPlus_DiagnosticPorts",
        "NUGET_PLUGIN_PATHS",
        "NUGET_NETCORE_PLUGIN_PATHS",
        "NUGET_NETFX_PLUGIN_PATHS",
        "DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR",
        "DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR",
        "DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER",
        "MSBuildSDKsPath",
        "MSBuildExtensionsPath",
        "MSBUILD_EXE_PATH",
        "DOTNET_BUNDLE_EXTRACT_BASE_DIR",
    ];

    // The profiler family goes by prefix (CORECLR_PROFILER_PATH): the children that are not git lose all of it.
    private static readonly string[] _profilerFamilyNames =
    [
        "CORECLR_PROFILER_PATH",
        "CORECLR_PROFILER_PATH_32",
        "CORECLR_PROFILER_PATH_64",
        "CORECLR_PROFILER_PATH_X",
        "CORECLR_NOTIFICATION_PROFILERS",
        "CORECLR_NOTIFICATION_PROFILERS_32",
        "CORECLR_NOTIFICATION_PROFILERS_64",
        "DOTNET_PROFILER_PATH",
        "DOTNET_PROFILER_PATH_32",
        "DOTNET_PROFILER_PATH_64",
        "DOTNET_PROFILER_PATH_ARM32",
        "DOTNET_PROFILER_PATH_ARM64",
        "DOTNET_NOTIFICATION_PROFILERS",
        "DOTNET_NOTIFICATION_PROFILERS_32",
        "DOTNET_NOTIFICATION_PROFILERS_ARM64",
    ];

    // Names that look like the class and are not: the prefix is a prefix, the exact names are exact. Every child keeps them.
    private static readonly string[] _lookAlikeNames =
    [
        "XCORECLR_PROFILER_PATH",
        "MY_TAR_OPTIONS",
        "TAR_OPTIONS_X",
        "OPENSSL_MODULES_X",
        "NODE_OPTIONS_X",
        "NODE_PATH_X",
        "CORECLR_PROFILER_X",
        "CORECLR_ENABLE_PROFILING_X",
        "DOTNET_STARTUP_HOOKS_X",
        "DOTNET_ADDITIONAL_DEPS_X",
        "OPENSSL_CONF_X",
        "OPENSSL_ENGINES_X",
        "XCORECLR_NOTIFICATION_PROFILERS",
        "CORECLR_NOTIFICATION_PROFILER",
        "CORECLR_ENABLE_NOTIFICATION_PROFILERS_X",
        "DOTNET_SHARED_STORE_X",
        "XDOTNET_SHARED_STORE",
        "DOTNET_PROFILERX",
        "DOTNET_ENABLE_PROFILING_X",
        "DOTNET_ENABLE_NOTIFICATION_PROFILERS_X",
        "XDOTNET_PROFILER_PATH",
        "XDOTNET_NOTIFICATION_PROFILERS",
        "DOTNET_NOTIFICATION_PROFILER",
        "XDOTNET_JitName",
        "DOTNET_JitNameX",
        "DOTNET_GCPathX",
        "DOTNET_GCNameX",
        "XCOMPlus_GCName",
        "COMPlus_JitNameX",
        "COMPlus_AltJitNameX",
        "COMPlus_DiagnosticPortsX",
        "NUGET_PLUGIN_PATHS_X",
        "XNUGET_PLUGIN_PATHS",
        "NUGET_PLUGINS_CACHE_PATH",
        "NUGET_NETCORE_PLUGIN_PATHS_X",
        "NUGET_NETFX_PLUGIN_PATHS_X",
        "DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR_X",
        "DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR_X",
        "DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER_X",
        "MSBuildSDKsPath_X",
        "XMSBuildSDKsPath",
        "MSBuildExtensionsPathX",
        "XMSBUILDADDITIONALSDKRESOLVERSFOLDER",
        "MSBUILD_EXE_PATH_X",
        "LOCPATH_X",
        "XLOCPATH",
        "RSH_X",
        "XRSH",
        "DOTNET_BUNDLE_EXTRACT_BASE_DIR_X",
        "DOTNET_ROOT",
        "DOTNET_ROOT_X64",
        "DOTNET_CLI_TELEMETRY_OPTOUT",
    ];

    // #1219: the locale's half, tar's remote shell and the shell's exported functions.
    private static readonly string[] _newClassNames = ["GCONV_PATH", "LOCPATH", "RSH", "BASH_FUNC_hostile%%"];

    // #1219: the MSBuild redirections in the spellings MSBuild reads as the same property.
    private static readonly string[] _msbuildSpellings =
    [
        "MSBuildExtensionsPath",
        "msbuildextensionspath",
        "MSBUILDEXTENSIONSPATH32",
        "MSBuildExtensionsPath64",
        "MSBUILDADDITIONALSDKRESOLVERSFOLDER",
        "MSBuildAdditionalSdkResolversFolder_NETCORE",
        "msbuildsdkspath",
        "msbuild_exe_path",
    ];

    // The shell's half and the loader's half: every child loses them, git or not.
    private static readonly string[] _shellAndLoaderNames =
    [
        "BASH_ENV",
        "ENV",
        "LD_PRELOAD",
        "LD_LIBRARY_PATH",
    ];

    public static TheoryData<string> NonGitMethods => [EnvironmentName, PathName];

    public static TheoryData<string> GitMethods => [ApplyName, AllowingFetchName];

    // #1219: the names the class gained, one row per name and per child that keeps the inherited environment.
    public static TheoryData<string, string> LocaleShellFunctionAndRemoteShellRows => Rows([PathName, StripName], _newClassNames);

    // #1219: the MSBuild redirections go whatever their case, from every child that is not git.
    public static TheoryData<string, string> MsbuildRedirectionRows => Rows([EnvironmentName, PathName, StripName], _msbuildSpellings);

    private static TheoryData<string, string> Rows(string[] methods, string[] names)
    {
        TheoryData<string, string> rows = [];
        foreach (string method in methods)
        {
            foreach (string name in names)
            {
                rows.Add(method, name);
            }
        }

        return rows;
    }

    private static ProcessStartInfo NewStartInfo() => new("child") { UseShellExecute = false };

    // The three methods the git rows share run through their one dispatch; only ApplyPath is this class's own. The root is
    // that class's: the rows here read the interpreter names, never the PATH the root filters.
    private static void Run(string method, ProcessStartInfo startInfo)
    {
        if (method is PathName)
        {
            GitEnvironment.ApplyPath(startInfo, _root);
            return;
        }

        if (method is StripName)
        {
            GitEnvironment.StripInterpreter(startInfo);
            return;
        }

        GitEnvironmentTests.Run(method, startInfo);
    }

    private static void Plant(ProcessStartInfo startInfo)
    {
        foreach (string name in _interpreterNames.Concat(_shellAndLoaderNames))
        {
            startInfo.Environment[name] = "/checkout/hostile";
        }
    }

    // 1. The children that are not git lose the whole class.
    [Theory]
    [MemberData(nameof(NonGitMethods))]
    public void ANonGitChildLosesTheWholeInterpreterClass(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        Plant(startInfo);

        Run(method, startInfo);

        Assert.All(_interpreterNames, name => Assert.False(startInfo.Environment.ContainsKey(name), name));
        Assert.All(_shellAndLoaderNames, name => Assert.False(startInfo.Environment.ContainsKey(name), name));
    }

    // 2. ApplyPath: the PATH is #921's filtered one, and the rest of the environment arrives wholesale.
    [Fact]
    public void TheApplyPathChildKeepsTheFilteredPathAndTheRestOfTheEnvironment()
    {
        ProcessStartInfo startInfo = NewStartInfo();
        Plant(startInfo);
        string hostilePath = "relative-hostile" + Path.PathSeparator + Path.Combine(_root, "bin") + Path.PathSeparator;
        startInfo.Environment["PATH"] = hostilePath;
        startInfo.Environment["SY11A_UNRELATED"] = "kept";
        startInfo.Environment["NODE_OPTIONS_X"] = "kept";
        startInfo.Environment["MY_LD_X"] = "kept";

        GitEnvironment.ApplyPath(startInfo, _root);

        Assert.Equal(GitExecutable.SafePath(_root), startInfo.Environment["PATH"], StringComparer.Ordinal);
        Assert.NotEqual(hostilePath, startInfo.Environment["PATH"], StringComparer.Ordinal);
        Assert.Equal("kept", startInfo.Environment["SY11A_UNRELATED"]);
        Assert.Equal("kept", startInfo.Environment["NODE_OPTIONS_X"]);
        Assert.Equal("kept", startInfo.Environment["MY_LD_X"]);
    }

    // 3. The git children keep #952's behaviour: the shell's and the loader's half go, the other names of the class still arrive.
    [Theory]
    [MemberData(nameof(GitMethods))]
    public void AGitChildLosesTheShellAndLoaderHalvesAndKeepsTheOtherNames(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        Plant(startInfo);

        Run(method, startInfo);

        Assert.All(_shellAndLoaderNames, name => Assert.False(startInfo.Environment.ContainsKey(name), name));
        Assert.All(_interpreterNames, name => Assert.Equal("/checkout/hostile", startInfo.Environment[name]));
    }

    // 4. The profiler family goes by prefix, on the non-git path only.
    [Theory]
    [MemberData(nameof(NonGitMethods))]
    public void ANonGitChildLosesTheWholeProfilerPathFamilyByPrefix(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        foreach (string name in _profilerFamilyNames)
        {
            startInfo.Environment[name] = "/checkout/hostile";
        }

        Run(method, startInfo);

        Assert.All(_profilerFamilyNames, name => Assert.False(startInfo.Environment.ContainsKey(name), name));
    }

    // 5. The prefix is a prefix and the exact names are exact: look-alikes survive every method.
    [Theory]
    [MemberData(nameof(NonGitMethods))]
    [MemberData(nameof(GitMethods))]
    public void ALookAlikeNameKeepsItsValueInEveryChild(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        foreach (string name in _lookAlikeNames)
        {
            startInfo.Environment[name] = "kept";
        }

        Run(method, startInfo);

        Assert.All(_lookAlikeNames, name => Assert.Equal("kept", startInfo.Environment[name]));
    }

    // 6. The git children keep the profiler family: the deliberate difference between the families.
    [Theory]
    [MemberData(nameof(GitMethods))]
    public void AGitChildKeepsTheWholeProfilerPathFamily(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        foreach (string name in _profilerFamilyNames)
        {
            startInfo.Environment[name] = "/checkout/hostile";
        }

        Run(method, startInfo);

        Assert.All(_profilerFamilyNames, name => Assert.Equal("/checkout/hostile", startInfo.Environment[name]));
    }

    // 7. Environment names carry case off Windows: a lower-case spelling is another variable and is kept (on Windows
    // the names have no case and the strip takes it, so the row asserts the Linux/macOS rule only).
    [Theory]
    [MemberData(nameof(NonGitMethods))]
    public void ALowerCaseSpellingIsAnotherVariableOffWindows(string method)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        ProcessStartInfo startInfo = NewStartInfo();
        startInfo.Environment["node_options"] = "kept";
        startInfo.Environment["tar_options"] = "kept";

        Run(method, startInfo);

        Assert.Equal("kept", startInfo.Environment["node_options"]);
        Assert.Equal("kept", startInfo.Environment["tar_options"]);
    }

    // 8. Off Windows the CoreCLR PAL looks an environment name up byte-exactly (src/coreclr/pal/src/misc/environ.cpp,
    // FindEnvVarValue), so a wrong-case spelling is not read by the runtime and is kept; Windows names have no case.
    [Theory]
    [MemberData(nameof(NonGitMethods))]
    public void AWrongCaseKnobSpellingIsKeptOffWindows(string method)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        ProcessStartInfo startInfo = NewStartInfo();
        startInfo.Environment["dotnet_jitname"] = "kept";
        startInfo.Environment["COMPLUS_GCPATH"] = "kept";

        Run(method, startInfo);

        Assert.Equal("kept", startInfo.Environment["dotnet_jitname"]);
        Assert.Equal("kept", startInfo.Environment["COMPLUS_GCPATH"]);
    }

    // 9. #1219: the locale's half (GCONV_PATH, LOCPATH), tar's remote shell (RSH) and the shell's exported functions
    // (BASH_FUNC_) reach no child that keeps the inherited environment.
    [Theory]
    [MemberData(nameof(LocaleShellFunctionAndRemoteShellRows))]
    public void AChildThatIsNotGitLosesTheLocaleTheRemoteShellAndTheExportedFunctions(string method, string name)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        startInfo.Environment[name] = "/checkout/hostile";
        startInfo.Environment["SY11A_UNRELATED"] = "kept";

        Run(method, startInfo);

        Assert.False(startInfo.Environment.ContainsKey(name), name);
        Assert.Equal("kept", startInfo.Environment["SY11A_UNRELATED"]);
    }

    // 10. #1219: MSBuild reads every environment variable as a property whose name carries no case, so each MSBuild
    // redirection goes in any case.
    [Theory]
    [MemberData(nameof(MsbuildRedirectionRows))]
    public void AChildThatIsNotGitLosesAnMsbuildRedirectionInAnyCase(string method, string name)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        startInfo.Environment[name] = "/checkout/hostile";

        Run(method, startInfo);

        Assert.False(startInfo.Environment.ContainsKey(name), name);
    }

    // 11. #1219: the git children lose LOCPATH beside GCONV_PATH, the locale's half every child takes.
    [Theory]
    [MemberData(nameof(GitMethods))]
    public void AGitChildLosesTheLocaleData(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        startInfo.Environment["LOCPATH"] = "/checkout/hostile";
        startInfo.Environment["GCONV_PATH"] = "/checkout/hostile";

        Run(method, startInfo);

        Assert.False(startInfo.Environment.ContainsKey("LOCPATH"), "LOCPATH");
        Assert.False(startInfo.Environment.ContainsKey("GCONV_PATH"), "GCONV_PATH");
    }
}
