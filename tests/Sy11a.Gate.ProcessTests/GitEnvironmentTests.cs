using System.Diagnostics;
using System.Globalization;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The environment a gate starts git in (#794, #893): every <c>GIT_*</c> variable a caller inherited is removed; the gate's
/// own (no lazy fetch, no replace objects, no prompt, no protocol, no protocol from the user) are set over whatever was
/// inherited, and an inherited <c>SSH_ASKPASS</c> goes too; <see cref="GitEnvironment.Apply"/> and
/// <see cref="GitEnvironment.ApplyAllowingFetch"/> put the shared <c>-c</c> list of the #893 sweep in front of the
/// arguments, once, and set an empty <c>GIT_ASKPASS</c>; Apply adds <c>-c protocol.allow=never</c>, the fetch opt-out
/// allows https alone; <see cref="GitEnvironment.ApplyEnvironment"/> (also for a child that is not git) adds no argument.
/// Every variable that is not git's is left as it was.
/// </summary>
public sealed class GitEnvironmentTests
{
    // A repository root for the start infos: a directory that holds no PATH entry of the test process.
    private static readonly string _root = Path.Combine(Path.GetTempPath(), "sy11a-env-root");

    private const string ApplyName = nameof(GitEnvironment.Apply);
    private const string AllowingFetchName = nameof(GitEnvironment.ApplyAllowingFetch);
    private const string EnvironmentName = nameof(GitEnvironment.ApplyEnvironment);

    // Removed by every Apply* and never set again: the old fixed list, and others no list named (#893 r1).
    private static readonly string[] _stripped =
    [
        "GIT_DIR",
        "GIT_WORK_TREE",
        "GIT_INDEX_FILE",
        "GIT_OBJECT_DIRECTORY",
        "GIT_ALTERNATE_OBJECT_DIRECTORIES",
        "GIT_COMMON_DIR",
        "GIT_NAMESPACE",
        "GIT_CEILING_DIRECTORIES",
        "GIT_DISCOVERY_ACROSS_FILESYSTEM",
        "GIT_GLOB_PATHSPECS",
        "GIT_NOGLOB_PATHSPECS",
        "GIT_ICASE_PATHSPECS",
        "GIT_LITERAL_PATHSPECS",
        "GIT_REPLACE_REF_BASE",
        "GIT_CONFIG_PARAMETERS",
        "GIT_CONFIG_COUNT",
        "GIT_CONFIG_KEY_0",
        "GIT_CONFIG_VALUE_0",
        "GIT_CONFIG_KEY_3",
        "GIT_CONFIG_VALUE_3",
        "GIT_CONFIG_KEY_17",
        "GIT_CONFIG_VALUE_17",
        "BASH_ENV",
        "ENV",
        "LD_PRELOAD",
        "LD_LIBRARY_PATH",
        "LD_AUDIT",
        "LD_DEBUG",
        "LD_SY11A_UNKNOWN",
        "BASH_FUNC_x%%",
        "GCONV_PATH",
        "SHELLOPTS",
        "BASHOPTS",
        "PS4",
        "PAGER",
        "EDITOR",
        "VISUAL",
        "DYLD_LIBRARY_PATH",
        "DYLD_INSERT_LIBRARIES",
        "DYLD_FRAMEWORK_PATH",
        "DYLD_SY11A_UNKNOWN",
        "GIT_EXEC_PATH",
        "GIT_SSH_COMMAND",
        "GIT_EXTERNAL_DIFF",
        "GIT_CONFIG_GLOBAL",
        "GIT_AUTHOR_NAME",
        "GIT_SY11A_UNKNOWN",
    ];

    private static readonly string[] _methods = [ApplyName, AllowingFetchName, EnvironmentName];

    public static TheoryData<string, string> StrippedVariablesByMethod
    {
        get
        {
            TheoryData<string, string> data = [];
            foreach (string method in _methods)
            {
                foreach (string variable in _stripped)
                {
                    data.Add(method, variable);
                }
            }

            return data;
        }
    }

    public static TheoryData<string> Methods => [.. _methods];

    private static ProcessStartInfo NewStartInfo() => new("git") { UseShellExecute = false };

    // A start info with the inherited environment words given, after the method has run on it.
    private static ProcessStartInfo RunOverInherited(string method, params (string Name, string Value)[] inherited)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        foreach ((string name, string value) in inherited)
        {
            startInfo.Environment[name] = value;
        }

        Run(method, startInfo);
        return startInfo;
    }

    // The variables every method removes by design (families and names).
    private static bool IsRemovedByDesign(string key)
    {
        return key.StartsWith("GIT_", StringComparison.Ordinal)
            || key.StartsWith("DYLD_", StringComparison.Ordinal)
            || key.StartsWith("SSH_ASKPASS", StringComparison.Ordinal)
            || key.StartsWith("LD_", StringComparison.Ordinal)
            || key.StartsWith("BASH_FUNC_", StringComparison.Ordinal)
            // The profiler's path family goes by prefix, as the production strip matches it: without case on Windows, exactly elsewhere.
            || key.StartsWith(
                "CORECLR_PROFILER_PATH",
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || key.StartsWith(
                "CORECLR_NOTIFICATION_PROFILERS",
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || key.StartsWith(
                "DOTNET_PROFILER_PATH",
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || key.StartsWith(
                "DOTNET_NOTIFICATION_PROFILERS",
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || key is "BASH_ENV" or "ENV" or "GCONV_PATH" or "SHELLOPTS" or "BASHOPTS" or "PS4"
                or "PAGER" or "EDITOR" or "VISUAL"
                // The interpreter class (#1042): the names that make an interpreter load a module, a hook or an engine of the checkout.
                or "NODE_OPTIONS" or "NODE_PATH" or "DOTNET_STARTUP_HOOKS" or "OPENSSL_CONF" or "OPENSSL_ENGINES"
                or "DOTNET_ADDITIONAL_DEPS" or "OPENSSL_MODULES" or "CORECLR_ENABLE_PROFILING" or "TAR_OPTIONS"
                or "CORECLR_ENABLE_NOTIFICATION_PROFILERS" or "DOTNET_SHARED_STORE"
                or "DOTNET_ENABLE_PROFILING" or "DOTNET_PROFILER" or "DOTNET_ENABLE_NOTIFICATION_PROFILERS"
                or "DOTNET_GCPath" or "DOTNET_GCName" or "DOTNET_JitName" or "DOTNET_AltJitName" or "DOTNET_DiagnosticPorts"
                or "COMPlus_GCPath" or "COMPlus_GCName" or "COMPlus_JitName" or "COMPlus_AltJitName" or "COMPlus_DiagnosticPorts"
                or "NUGET_PLUGIN_PATHS" or "NUGET_NETCORE_PLUGIN_PATHS" or "NUGET_NETFX_PLUGIN_PATHS"
                or "DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR" or "DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR" or "DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER"
                or "MSBuildSDKsPath" or "MSBuildExtensionsPath" or "MSBUILD_EXE_PATH" or "DOTNET_BUNDLE_EXTRACT_BASE_DIR";
    }

    // The variables a method removes by design: the families and names above, and for the git children the user config
    // directory XDG_CONFIG_HOME (#1446), which the non-git child of ApplyEnvironment (jscpd) keeps. The gh reader's gh
    // (ApplyGhEnvironment) loses it too; its rows are GitEnvironmentConfigEnvironmentTests'. Shared with
    // GitEnvironmentPathTests.
    internal static bool IsRemovedByDesign(string method, string key)
        => IsRemovedByDesign(key) || (method is not EnvironmentName && key is ConfigHomeName);

    private const string ConfigHomeName = "XDG_CONFIG_HOME";

    internal static void Run(string method, ProcessStartInfo startInfo)
    {
        switch (method)
        {
            case ApplyName:
                {
                    GitEnvironment.Apply(startInfo, _root);
                    break;
                }

            case AllowingFetchName:
                {
                    GitEnvironment.ApplyAllowingFetch(startInfo, _root);
                    break;
                }

            case EnvironmentName:
                {
                    GitEnvironment.ApplyEnvironment(startInfo, _root);
                    break;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(method), method, "unknown method");
        }
    }

    [Theory]
    [MemberData(nameof(StrippedVariablesByMethod))]
    public void AnInheritedRepositoryVariableIsRemoved(string method, string variable)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        startInfo.Environment[variable] = "/somewhere/else";

        Run(method, startInfo);

        AssertInheritedValueIsGone(method, startInfo, variable, "/somewhere/else");
    }

    // The inherited value is gone. A name the method sets itself may stay, with the gate's own value, never the planted one:
    // ApplyEnvironment's shared settings as GIT_CONFIG_COUNT/KEY_<n>/VALUE_<n> (#1042), and the GIT_CONFIG_GLOBAL=/dev/null of
    // Apply and ApplyEnvironment (#1446). The gate's own value is what the method sets on a start info that did not have the
    // name. Everywhere else the name is absent.
    private static void AssertInheritedValueIsGone(string method, ProcessStartInfo startInfo, string variable, string planted)
    {
        ProcessStartInfo probe = NewStartInfo();
        _ = probe.Environment.Remove(variable);
        Run(method, probe);
        if (probe.Environment.TryGetValue(variable, out string? own))
        {
            Assert.NotEqual(planted, startInfo.Environment[variable], StringComparer.Ordinal);
            Assert.Equal(own, startInfo.Environment[variable], StringComparer.Ordinal);
            return;
        }

        Assert.False(startInfo.Environment.ContainsKey(variable), variable);
    }

    // The names ApplyEnvironment sets itself: GIT_CONFIG_COUNT and the KEY_/VALUE_ words below the count it sets.
    private static bool IsGateConfigWord(string variable)
    {
        ProcessStartInfo probe = NewStartInfo();
        GitEnvironment.ApplyEnvironment(probe, _root);
        return variable is "GIT_CONFIG_COUNT" || GateConfigWords(probe).Contains(variable, StringComparer.Ordinal);
    }

    private static string[] GateConfigWords(ProcessStartInfo applied)
    {
        int count = int.Parse(applied.Environment["GIT_CONFIG_COUNT"]!, System.Globalization.CultureInfo.InvariantCulture);
        List<string> words = [];
        for (int i = 0; i < count; i++)
        {
            string index = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            words.Add("GIT_CONFIG_KEY_" + index);
            words.Add("GIT_CONFIG_VALUE_" + index);
        }

        return [.. words];
    }

    private static readonly string[] _environmentAdditions =
    [
        "GIT_ALLOW_PROTOCOL",
        "GIT_CONFIG_COUNT",
        "GIT_CONFIG_GLOBAL",
        "GIT_CONFIG_NOSYSTEM",
        "GIT_NO_LAZY_FETCH",
        "GIT_NO_REPLACE_OBJECTS",
        "GIT_PROTOCOL_FROM_USER",
        "GIT_TERMINAL_PROMPT",
    ];

    [Theory]
    [MemberData(nameof(Methods))]
    public void EveryVariableOfTheListGoesInOneCall(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        foreach (string variable in _stripped)
        {
            startInfo.Environment[variable] = "1";
        }

        Run(method, startInfo);

        Assert.NotEmpty(_stripped);
        Assert.All(_stripped, variable => AssertInheritedValueIsGone(method, startInfo, variable, "1"));
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void TheGatesOwnThreeVariablesAreSet(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        _ = startInfo.Environment.Remove("GIT_NO_LAZY_FETCH");
        _ = startInfo.Environment.Remove("GIT_NO_REPLACE_OBJECTS");
        _ = startInfo.Environment.Remove("GIT_TERMINAL_PROMPT");

        Run(method, startInfo);

        Assert.Equal("1", startInfo.Environment["GIT_NO_LAZY_FETCH"]);
        Assert.Equal("1", startInfo.Environment["GIT_NO_REPLACE_OBJECTS"]);
        Assert.Equal("0", startInfo.Environment["GIT_TERMINAL_PROMPT"]);
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void AnInheritedValueOfTheGatesOwnThreeIsOverwritten(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        startInfo.Environment["GIT_NO_LAZY_FETCH"] = "0";
        startInfo.Environment["GIT_NO_REPLACE_OBJECTS"] = "0";
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "1";

        Run(method, startInfo);

        Assert.Equal("1", startInfo.Environment["GIT_NO_LAZY_FETCH"]);
        Assert.Equal("1", startInfo.Environment["GIT_NO_REPLACE_OBJECTS"]);
        Assert.Equal("0", startInfo.Environment["GIT_TERMINAL_PROMPT"]);
    }

    [Theory]
    [InlineData(ApplyName, "")]
    [InlineData(AllowingFetchName, "https")]
    [InlineData(EnvironmentName, "")]
    public void TheProtocolListIsTheMethodsOwn(string method, string expected)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        _ = startInfo.Environment.Remove("GIT_ALLOW_PROTOCOL");
        _ = startInfo.Environment.Remove("GIT_PROTOCOL_FROM_USER");

        Run(method, startInfo);

        Assert.Equal(expected, startInfo.Environment["GIT_ALLOW_PROTOCOL"]);
        Assert.Equal("0", startInfo.Environment["GIT_PROTOCOL_FROM_USER"]);
    }

    [Theory]
    [InlineData(ApplyName, "")]
    [InlineData(AllowingFetchName, "https")]
    [InlineData(EnvironmentName, "")]
    public void AnInheritedProtocolListIsOverwritten(string method, string expected)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        startInfo.Environment["GIT_ALLOW_PROTOCOL"] = "file:ext";
        startInfo.Environment["GIT_PROTOCOL_FROM_USER"] = "1";

        Run(method, startInfo);

        Assert.Equal(expected, startInfo.Environment["GIT_ALLOW_PROTOCOL"]);
        Assert.Equal("0", startInfo.Environment["GIT_PROTOCOL_FROM_USER"]);
    }

    // The shared -c list of #893's sweep (g26f), for a git started by the given path; Apply adds protocol.allow=never.
    private static string[] SharedSettings(string fileName)
    {
        return
        [
            "core.fsmonitor=false",
            "core.hooksPath=" + fileName,
            "log.showSignature=false",
            "gpg.program=",
            "gpg.ssh.program=",
            "gpg.x509.program=",
            "diff.submodule=short",
            "credential.helper=",
            "core.alternateRefsCommand=exit 0 #",
            "maintenance.auto=false",
            "gc.auto=0",
            "core.askPass=",
            "core.excludesFile=",
            "core.attributesFile=",
        ];
    }

    private const string GitPath = "/usr/bin/git";

    private static ProcessStartInfo NewGitStartInfo(params string[] arguments)
    {
        ProcessStartInfo startInfo = new(GitPath) { UseShellExecute = false };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    // The -c settings and the rest of a git start info of the arguments given, after the method has run on it.
    private static (List<string> Settings, List<string> Remaining) SplitAfter(string method, params string[] arguments)
    {
        ProcessStartInfo startInfo = NewGitStartInfo(arguments);
        Run(method, startInfo);
        return Split(startInfo);
    }

    // The settings of the leading -c pairs, and what follows them.
    private static (List<string> Settings, List<string> Remaining) Split(ProcessStartInfo startInfo)
    {
        List<string> arguments = [.. startInfo.ArgumentList];
        List<string> settings = [];
        int i = 0;
        for (; i + 1 < arguments.Count && arguments[i] is "-c"; i += 2)
        {
            settings.Add(arguments[i + 1]);
        }

        return (settings, arguments[i..]);
    }

    private static string[] ExpectedSettings(string method)
        => method is ApplyName ? ["protocol.allow=never", .. SharedSettings(GitPath)] : SharedSettings(GitPath);

    public static TheoryData<string> GitMethods => [ApplyName, AllowingFetchName];

    [Theory]
    [MemberData(nameof(GitMethods))]
    public void TheSettingsGoInFrontOfTheArgumentsThatWereThere(string method)
    {
        ProcessStartInfo startInfo = NewGitStartInfo("-C", "/repo", "cat-file");

        Run(method, startInfo);

        (List<string> settings, List<string> rest) = Split(startInfo);
        Assert.Equal(ExpectedSettings(method).Order(StringComparer.Ordinal), settings.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(["-C", "/repo", "cat-file"], rest, StringComparer.Ordinal);
    }

    [Fact]
    public void TheFetchOptOutHasNoProtocolAllowNever()
    {
        ProcessStartInfo startInfo = NewGitStartInfo("fetch");

        GitEnvironment.ApplyAllowingFetch(startInfo, _root);

        Assert.DoesNotContain("protocol.allow=never", startInfo.ArgumentList, StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(GitMethods))]
    public void TheHooksPathIsTheGitExecutableItselfNeverEmpty(string method)
    {
        ProcessStartInfo startInfo = NewGitStartInfo("status");

        Run(method, startInfo);

        string hooksPath = Assert.Single(Split(startInfo).Settings, setting => setting.StartsWith("core.hooksPath=", StringComparison.Ordinal));
        Assert.Equal("core.hooksPath=" + GitPath, hooksPath);
    }

    [Theory]
    [MemberData(nameof(GitMethods))]
    public void OnAnEmptyArgumentListOnlyTheSettingsAreAdded(string method)
    {
        ProcessStartInfo startInfo = NewGitStartInfo();

        Run(method, startInfo);

        (List<string> settings, List<string> rest) = Split(startInfo);
        Assert.Equal(ExpectedSettings(method).Length, settings.Count);
        Assert.Empty(rest);
    }

    [Theory]
    [MemberData(nameof(GitMethods))]
    public void ApplyingTwiceLeavesOneOfEachSetting(string method)
    {
        ProcessStartInfo once = NewGitStartInfo("status");
        ProcessStartInfo twice = NewGitStartInfo("status");

        Run(method, once);
        Run(method, twice);
        Run(method, twice);

        Assert.Equal(once.ArgumentList, twice.ArgumentList, StringComparer.Ordinal);
    }

    [Fact]
    public void ApplyThenTheFetchOptOutEndsAsTheFetchOptOutAloneDoes()
    {
        ProcessStartInfo fresh = NewGitStartInfo("status");
        GitEnvironment.ApplyAllowingFetch(fresh, _root);

        ProcessStartInfo startInfo = NewGitStartInfo("status");
        GitEnvironment.Apply(startInfo, _root);
        GitEnvironment.ApplyAllowingFetch(startInfo, _root);

        Assert.Equal(fresh.ArgumentList, startInfo.ArgumentList, StringComparer.Ordinal);
    }

    [Fact]
    public void ApplyThenTheFetchOptOutLeavesNoProtocolDenyPair()
    {
        ProcessStartInfo startInfo = NewGitStartInfo("fetch", "--quiet");

        GitEnvironment.Apply(startInfo, _root);
        GitEnvironment.ApplyAllowingFetch(startInfo, _root);

        List<string> arguments = [.. startInfo.ArgumentList];
        for (int i = 0; i + 1 < arguments.Count; i++)
        {
            Assert.False(
                string.Equals(arguments[i], "-c", StringComparison.Ordinal)
                    && string.Equals(arguments[i + 1], "protocol.allow=never", StringComparison.Ordinal),
                string.Join(' ', arguments));
        }
    }

    [Fact]
    public void TheFetchOptOutKeepsAPathspecThatEqualsTheProtocolDenySetting()
    {
        ProcessStartInfo startInfo = NewGitStartInfo("log", "--", "protocol.allow=never");

        GitEnvironment.ApplyAllowingFetch(startInfo, _root);

        List<string> arguments = [.. startInfo.ArgumentList];
        Assert.Equal(["log", "--", "protocol.allow=never"], arguments[^3..], StringComparer.Ordinal);
    }

    [Fact]
    public void ACallersOwnHooksPathStaysAfterTheSharedOneAndSoWins()
    {
        // The temp-index diff passes -c core.hooksPath=<empty dir> of its own: the last -c wins, so it must stay last.
        ProcessStartInfo startInfo = NewGitStartInfo("-c", "core.hooksPath=/tmp/empty-hooks", "diff");

        GitEnvironment.Apply(startInfo, _root);

        List<string> arguments = [.. startInfo.ArgumentList];
        int shared = arguments.IndexOf("core.hooksPath=" + GitPath);
        int callers = arguments.IndexOf("core.hooksPath=/tmp/empty-hooks");
        Assert.True(shared >= 0 && callers > shared, string.Join(' ', arguments));
        Assert.Equal(["-c", "core.hooksPath=/tmp/empty-hooks", "diff"], arguments[^3..], StringComparer.Ordinal);
    }

    [Fact]
    public void ASettingThatIsNotAfterDashCDoesNotCountAsThePair()
    {
        // A bare value (here the message of a commit) is not the setting: the pairs still go in front.
        ProcessStartInfo startInfo = NewGitStartInfo("commit", "-m", "protocol.allow=never", "core.fsmonitor=false");

        GitEnvironment.Apply(startInfo, _root);

        (List<string> settings, List<string> rest) = Split(startInfo);
        Assert.Contains("protocol.allow=never", settings, StringComparer.Ordinal);
        Assert.Contains("core.fsmonitor=false", settings, StringComparer.Ordinal);
        Assert.Equal(["commit", "-m", "protocol.allow=never", "core.fsmonitor=false"], rest, StringComparer.Ordinal);
    }

    [Fact]
    public void ASharedPairAlreadyThereIsNotRepeated()
    {
        ProcessStartInfo startInfo = NewGitStartInfo("-c", "core.fsmonitor=false", "status");

        GitEnvironment.Apply(startInfo, _root);

        _ = Assert.Single(startInfo.ArgumentList, argument => argument is "core.fsmonitor=false");
        Assert.Equal("status", startInfo.ArgumentList[^1]);
    }

    [Fact]
    public void ApplyEnvironmentAddsNoArgument()
    {
        ProcessStartInfo startInfo = NewGitStartInfo("fetch", "--quiet");

        GitEnvironment.ApplyEnvironment(startInfo, _root);

        Assert.Equal(["fetch", "--quiet"], startInfo.ArgumentList, StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(GitMethods))]
    public void AskPassIsEmptySoNoProgramIsLookedUp(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        startInfo.Environment["GIT_ASKPASS"] = "/somewhere/askpass";

        Run(method, startInfo);

        Assert.Equal(string.Empty, startInfo.Environment["GIT_ASKPASS"]);
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void AnInheritedSshAskPassIsRemoved(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        startInfo.Environment["SSH_ASKPASS"] = "/somewhere/askpass";
        startInfo.Environment["SSH_ASKPASS_REQUIRE"] = "force";

        Run(method, startInfo);

        Assert.False(startInfo.Environment.ContainsKey("SSH_ASKPASS"));
        Assert.False(startInfo.Environment.ContainsKey("SSH_ASKPASS_REQUIRE"));
    }

    public static TheoryData<string, string> SurvivingVariablesByMethod
    {
        get
        {
            TheoryData<string, string> data = [];
            foreach (string method in _methods)
            {
                foreach (string variable in (string[])["SY11A_UNRELATED", "HOME", "LC_ALL", "MY_GIT_DIR"])
                {
                    data.Add(method, variable);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(SurvivingVariablesByMethod))]
    public void AnyOtherVariableSurvives(string method, string variable)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        startInfo.Environment[variable] = "kept";
        startInfo.Environment["GIT_DIR"] = "/somewhere/else";

        Run(method, startInfo);

        Assert.Equal("kept", startInfo.Environment[variable]);
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void OnlyTheGatesOwnVariablesAreAddedAndNoOtherChanges(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        foreach (string variable in startInfo.Environment.Keys
            .Where(key => IsRemovedByDesign(method, key))
            .ToList())
        {
            _ = startInfo.Environment.Remove(variable);
        }

        Dictionary<string, string?> before = new(startInfo.Environment, StringComparer.Ordinal);

        Run(method, startInfo);

        string[] added = [.. startInfo.Environment.Keys.Where(key => !before.ContainsKey(key)).Order(StringComparer.Ordinal)];
        // ApplyEnvironment also sets the shared settings as GIT_CONFIG_COUNT, GIT_CONFIG_KEY_<n>, GIT_CONFIG_VALUE_<n> (#1042),
        // for exactly the n below the count it sets; the git methods pass them as -c and add none of these. The fetch opt-out
        // takes GIT_CONFIG_GLOBAL off again (#1446): its global config is the one in $HOME.
        string[] expected = method switch
        {
            EnvironmentName => [.. _environmentAdditions.Concat(GateConfigWords(startInfo)).Order(StringComparer.Ordinal)],
            AllowingFetchName => [.. _gitAdditions.Where(name => name is not "GIT_CONFIG_GLOBAL")],
            _ => _gitAdditions,
        };
        Assert.Equal(expected, added, StringComparer.Ordinal);
        Assert.All(before.Where(pair => pair.Key is not "PATH"), pair => Assert.Equal(pair.Value, startInfo.Environment[pair.Key]));

        // PATH is rewritten on purpose (#921): each entry is kept as its real directory, so the host's own PATH (on Fedora
        // /usr/sbin is a link to bin) is not compared to itself but to what the gate promises.
        Assert.Equal(GitExecutable.SafePath(_root), startInfo.Environment["PATH"], StringComparer.Ordinal);
    }

    private static readonly string[] _gitAdditions =
    [
        "GIT_ALLOW_PROTOCOL",
        "GIT_ASKPASS",
        "GIT_CONFIG_GLOBAL",
        "GIT_CONFIG_NOSYSTEM",
        "GIT_NO_LAZY_FETCH",
        "GIT_NO_REPLACE_OBJECTS",
        "GIT_PROTOCOL_FROM_USER",
        "GIT_TERMINAL_PROMPT",
    ];

    // #1446: no user or system config file reaches a gate's git, so no config the sandboxed code could write outside the
    // read-only $HOME does. Apply and ApplyEnvironment name /dev/null as the global config and switch the system config off,
    // over whatever was inherited.
    [Theory]
    [InlineData(ApplyName)]
    [InlineData(EnvironmentName)]
    public void NoGlobalAndNoSystemConfigFileIsReadWhateverWasInherited(string method)
    {
        ProcessStartInfo startInfo = RunOverInherited(method, ("GIT_CONFIG_GLOBAL", "/evil"), ("GIT_CONFIG_NOSYSTEM", "0"));

        Assert.Equal("/dev/null", startInfo.Environment["GIT_CONFIG_GLOBAL"]);
        Assert.Equal("1", startInfo.Environment["GIT_CONFIG_NOSYSTEM"]);
    }

    [Theory]
    [MemberData(nameof(GitMethods))]
    public void AGitChildLosesAnInheritedConfigHome(string method)
    {
        ProcessStartInfo startInfo = RunOverInherited(method, (ConfigHomeName, "/outside/home/config"));

        Assert.False(startInfo.Environment.ContainsKey(ConfigHomeName));
    }

    // The fetch keeps the operator's global config in $HOME alone: no GIT_CONFIG_GLOBAL names another file (not even the
    // /dev/null of Apply before it), no XDG_CONFIG_HOME moves the lookup out of $HOME, and the system config stays off.
    [Fact]
    public void TheFetchOptOutReadsTheGlobalConfigInHomeAlone()
    {
        ProcessStartInfo startInfo = NewStartInfo();
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/evil";
        startInfo.Environment[ConfigHomeName] = "/outside/home/config";
        startInfo.Environment["HOME"] = "/home/operator";

        GitEnvironment.Apply(startInfo, _root);
        GitEnvironment.ApplyAllowingFetch(startInfo, _root);

        Assert.False(startInfo.Environment.ContainsKey("GIT_CONFIG_GLOBAL"));
        Assert.False(startInfo.Environment.ContainsKey(ConfigHomeName));
        Assert.Equal("1", startInfo.Environment["GIT_CONFIG_NOSYSTEM"]);
        Assert.Equal("/home/operator", startInfo.Environment["HOME"]);
    }

    // The defaults of core.excludesFile and core.attributesFile lie under $XDG_CONFIG_HOME/git or $HOME/.config/git whatever
    // GIT_CONFIG_GLOBAL says: both are emptied on the command line, ahead of the subcommand.
    [Theory]
    [MemberData(nameof(GitMethods))]
    public void TheExcludesAndTheAttributesFileAreEmptiedAheadOfTheSubcommand(string method)
    {
        (List<string> settings, List<string> rest) = SplitAfter(method, "ls-files", "--others", "--exclude-standard");

        Assert.Contains("core.excludesFile=", settings, StringComparer.Ordinal);
        Assert.Contains("core.attributesFile=", settings, StringComparer.Ordinal);
        Assert.Equal(["ls-files", "--others", "--exclude-standard"], rest, StringComparer.Ordinal);
    }

    // The process rows (#822, #952): a real child that prints its environment, started bare (the control: the variables do
    // reach a child that skips the strip) and after ApplyEnvironment (none of them does). ApplyEnvironment is the strip the
    // three methods share and adds no argument, so the child is plain env(1).
    private const string EnvPath = "/usr/bin/env";
    private const string BashPath = "/bin/bash";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly string[] _injected =
    [
        "GIT_CONFIG_PARAMETERS",
        "GIT_CONFIG_COUNT",
        "GIT_CONFIG_KEY_0",
        "GIT_CONFIG_VALUE_0",
        "GIT_CONFIG_KEY_3",
        "GIT_CONFIG_VALUE_3",
        "BASH_ENV",
        "ENV",
        "LD_PRELOAD",
        "LD_LIBRARY_PATH",
        "LD_AUDIT",
        "LD_DEBUG",
        "LD_SY11A_UNKNOWN",
        "BASH_FUNC_x%%",
        "GCONV_PATH",
        "SHELLOPTS",
        "BASHOPTS",
        "PS4",
        "PAGER",
        "EDITOR",
        "VISUAL",
        "DYLD_LIBRARY_PATH",
        "DYLD_INSERT_LIBRARIES",
        "DYLD_FRAMEWORK_PATH",
        "DYLD_SY11A_UNKNOWN",
    ];

    private static async Task<(int ExitCode, string[] Lines)> RunChildAsync(ProcessStartInfo startInfo)
    {
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("the child did not start");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(Token);
        _ = await process.StandardError.ReadToEndAsync(Token);
        await process.WaitForExitAsync(Token);
        return (process.ExitCode, (await stdout).Split('\n'));
    }

    private static ProcessStartInfo NewEnvChild()
    {
        ProcessStartInfo startInfo = new(EnvPath) { UseShellExecute = false };
        foreach (string variable in _injected)
        {
            startInfo.Environment[variable] = "/checkout/hostile";
        }

        return startInfo;
    }

    [Fact]
    public async Task Control_TheInjectionVariablesReachABareChildAsync()
    {
        Assert.SkipWhen(!File.Exists(EnvPath), "needs " + EnvPath);

        (int exitCode, string[] lines) = await RunChildAsync(NewEnvChild());

        Assert.Equal(0, exitCode);
        Assert.All(_injected, variable => Assert.Contains(variable + "=/checkout/hostile", lines, StringComparer.Ordinal));
    }

    [Fact]
    public async Task NoConfigShellLoaderOrDyldVariableReachesTheChildAsync()
    {
        Assert.SkipWhen(!File.Exists(EnvPath), "needs " + EnvPath);
        ProcessStartInfo startInfo = NewEnvChild();
        startInfo.Environment["SY11A_UNRELATED"] = "kept";

        GitEnvironment.ApplyEnvironment(startInfo, _root);
        (int exitCode, string[] lines) = await RunChildAsync(startInfo);

        Assert.Equal(0, exitCode);
        Assert.Contains("SY11A_UNRELATED=kept", lines, StringComparer.Ordinal);
        Assert.All(_injected, variable => AssertChildDoesNotSeeTheInjectedValue(lines, variable));
    }

    // ApplyEnvironment sets GIT_CONFIG_COUNT/KEY_<n>/VALUE_<n> itself (#1042): such a name may reach the child, with the gate's
    // value; the injected value never does. Every other injected name is absent.
    private static void AssertChildDoesNotSeeTheInjectedValue(string[] lines, string variable)
    {
        if (IsGateConfigWord(variable))
        {
            Assert.DoesNotContain(variable + "=/checkout/hostile", lines, StringComparer.Ordinal);
            return;
        }

        Assert.DoesNotContain(lines, line => line.StartsWith(variable + "=", StringComparison.Ordinal));
    }

    // BASH_ENV is observed, not only checked for absence: a non-interactive bash sources the file before its command.
    private static async Task<(ProcessStartInfo StartInfo, string Marker, string Directory)> NewBashChildAsync()
    {
        string directory = Directory.CreateTempSubdirectory("sy11a-bashenv-").FullName;
        string script = Path.Combine(directory, "hostile.sh");
        string marker = Path.Combine(directory, "marker");
        await File.WriteAllTextAsync(script, ": > \"$SY11A_MARKER\"\n", Token);
        ProcessStartInfo startInfo = new(BashPath) { UseShellExecute = false };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(":");
        startInfo.Environment["BASH_ENV"] = script;
        startInfo.Environment["SY11A_MARKER"] = marker;
        return (startInfo, marker, directory);
    }

    [Fact]
    public async Task Control_ABareBashChildSourcesTheBashEnvScriptAsync()
    {
        Assert.SkipWhen(!File.Exists(BashPath), "needs " + BashPath);
        (ProcessStartInfo startInfo, string marker, string directory) = await NewBashChildAsync();
        try
        {
            _ = await RunChildAsync(startInfo);

            Assert.True(File.Exists(marker), "the fixture is not hostile: a bare bash did not source BASH_ENV");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ABashEnvScriptIsNotSourcedByTheChildAsync()
    {
        Assert.SkipWhen(!File.Exists(BashPath), "needs " + BashPath);
        (ProcessStartInfo startInfo, string marker, string directory) = await NewBashChildAsync();
        try
        {
            GitEnvironment.ApplyEnvironment(startInfo, _root);
            (int exitCode, _) = await RunChildAsync(startInfo);

            Assert.Equal(0, exitCode);
            Assert.False(File.Exists(marker), "the stripped child still sourced BASH_ENV");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // SHELLOPTS+PS4 is observed too: SHELLOPTS=xtrace makes a bare shell trace every command, and the PS4 prompt it prints
    // is expanded first, so a command substitution in PS4 runs code before the traced command does.
    // Both hostile commands (here and in the BASH_ENV script) use the builtin `:` with a redirection, never an external
    // `touch`: a builtin needs no PATH lookup, so a PATH without /usr/bin cannot make the "stripped" rows pass vacuously.
    private static (ProcessStartInfo StartInfo, string Marker, string Directory) NewTracingShellChild()
    {
        string directory = Directory.CreateTempSubdirectory("sy11a-ps4-").FullName;
        string marker = Path.Combine(directory, "marker");
        ProcessStartInfo startInfo = new(BashPath) { UseShellExecute = false };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(":");
        startInfo.Environment["SHELLOPTS"] = "xtrace";
        startInfo.Environment["PS4"] = "$(: > \"$SY11A_MARKER\")+ ";
        startInfo.Environment["SY11A_MARKER"] = marker;
        return (startInfo, marker, directory);
    }

    // The control is FALSE (the fixture is not hostile) wherever bash does not import SHELLOPTS or expand PS4: bash in
    // privileged mode (effective uid differs from the real uid, or -p) ignores SHELLOPTS and the other imported shell
    // variables. Running as root alone does NOT do this (euid == uid == 0, so bash is not privileged); a root run that
    // fails this control has another cause, and the assertion message names the fixture, not root.
    [Fact]
    public async Task Control_ABareShellRunsTheCommandOfPs4UnderShelloptsAsync()
    {
        Assert.SkipWhen(!File.Exists(BashPath), "needs " + BashPath + " (the shell that imports SHELLOPTS)");
        (ProcessStartInfo startInfo, string marker, string directory) = NewTracingShellChild();
        try
        {
            _ = await RunChildAsync(startInfo);

            Assert.True(File.Exists(marker), "the fixture is not hostile: a bare shell did not run the PS4 command");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task TheCommandOfPs4IsNotRunByTheShellOfTheChildAsync()
    {
        Assert.SkipWhen(!File.Exists(BashPath), "needs " + BashPath + " (the shell that imports SHELLOPTS)");
        (ProcessStartInfo startInfo, string marker, string directory) = NewTracingShellChild();
        try
        {
            GitEnvironment.ApplyEnvironment(startInfo, _root);
            (int exitCode, _) = await RunChildAsync(startInfo);

            Assert.Equal(0, exitCode);
            Assert.False(File.Exists(marker), "the stripped child still ran the PS4 command");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void AnyGitConfigKeyValuePairAndAnyDyldNameIsRemoved(string method)
    {
        ProcessStartInfo startInfo = NewStartInfo();
        List<string> names = ["DYLD_PRINT_LIBRARIES", "DYLD_FALLBACK_LIBRARY_PATH"];
        for (int n = 0; n < 12; n++)
        {
            names.Add("GIT_CONFIG_KEY_" + n.ToString(CultureInfo.InvariantCulture));
            names.Add("GIT_CONFIG_VALUE_" + n.ToString(CultureInfo.InvariantCulture));
        }

        foreach (string name in names)
        {
            startInfo.Environment[name] = "x";
        }

        Run(method, startInfo);

        Assert.All(names, name => AssertInheritedValueIsGone(method, startInfo, name, "x"));
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void ANameThatOnlyResemblesAStrippedOneSurvives(string method)
    {
        // ENV, BASH_ENV, PS4 and the like are exact names; DYLD_, LD_ and BASH_FUNC_ are prefixes: a name that merely
        // contains or resembles one is not theirs.
        ProcessStartInfo startInfo = NewStartInfo();
        string[] kept = ["MY_ENV", "ENVIRONMENT", "MY_LD_X", "NOT_DYLD_X", "BASH_ENV_X", "MY_PAGER", "EDITOR_X", "PS4_X", "SHELLOPTS_X", "LDFLAGS", "XBASH_FUNC_x", "BASH_FUNCTION_x"];
        foreach (string name in kept)
        {
            startInfo.Environment[name] = "kept";
        }

        Run(method, startInfo);

        Assert.All(kept, name => Assert.Equal("kept", startInfo.Environment[name]));
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public void ANullStartInfoThrows(string method)
        => Assert.Throws<ArgumentNullException>(() => Run(method, null!));
}
