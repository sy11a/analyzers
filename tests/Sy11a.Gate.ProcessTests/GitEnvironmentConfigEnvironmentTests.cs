using System.Diagnostics;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// A child that is not git but starts git (gh, jscpd) gets the gate's shared settings through GIT_CONFIG_COUNT,
/// GIT_CONFIG_KEY_n and GIT_CONFIG_VALUE_n, after the strip of any inherited GIT_CONFIG_* word. The gh reader's gh goes
/// through ApplyGhEnvironment (#1446): that environment, then no XDG_CONFIG_HOME for the git gh starts, and gh's own config
/// directory as GH_CONFIG_DIR, the one gh itself would resolve.
/// </summary>
public sealed class GitEnvironmentConfigEnvironmentTests
{
    private static readonly string _root = Path.Combine(Path.GetTempPath(), "sy11a-env-config-root");

    private static Dictionary<string, string> Pairs(ProcessStartInfo startInfo)
    {
        int count = int.Parse(startInfo.Environment["GIT_CONFIG_COUNT"]!, System.Globalization.CultureInfo.InvariantCulture);
        Dictionary<string, string> pairs = [with(StringComparer.Ordinal)];
        for (int i = 0; i < count; i++)
        {
            string index = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            pairs[startInfo.Environment["GIT_CONFIG_KEY_" + index]!] = startInfo.Environment["GIT_CONFIG_VALUE_" + index]!;
        }

        return pairs;
    }

    // A child's start info with the inherited environment words given, each name followed by its value.
    private static ProcessStartInfo GhWith(params string[] inherited)
    {
        ProcessStartInfo startInfo = new("/usr/bin/gh") { UseShellExecute = false };
        for (int i = 0; i + 1 < inherited.Length; i += 2)
        {
            startInfo.Environment[inherited[i]] = inherited[i + 1];
        }

        return startInfo;
    }

    [Fact]
    public void TheNonGitChildReceivesTheSharedSettingsAsGitConfigWords()
    {
        ProcessStartInfo startInfo = new("/usr/bin/gh") { UseShellExecute = false };

        GitEnvironment.ApplyEnvironment(startInfo, _root);

        Dictionary<string, string> pairs = Pairs(startInfo);
        Assert.Equal("false", pairs["core.fsmonitor"]);
        Assert.Equal("/usr/bin/gh", pairs["core.hooksPath"]);
        Assert.Equal(string.Empty, pairs["credential.helper"]);
        Assert.Equal(string.Empty, pairs["core.askPass"]);
        Assert.Equal("0", pairs["gc.auto"]);
    }

    // #1446: the non-git child of ApplyEnvironment (jscpd) keeps its config directory; the git it starts reads no global or
    // system config file, and no default excludes or attributes file under that directory. The gh reader's gh does not keep
    // it (ApplyGhEnvironment, the rows below).
    [Fact]
    public void TheNonGitChildKeepsItsConfigHomeAndItsGitReadsNoUserOrSystemConfig()
    {
        ProcessStartInfo startInfo = GhWith("XDG_CONFIG_HOME", "/outside/home/config", "GIT_CONFIG_GLOBAL", "/evil");

        GitEnvironment.ApplyEnvironment(startInfo, _root);

        Dictionary<string, string> pairs = Pairs(startInfo);
        Assert.Equal("/outside/home/config", startInfo.Environment["XDG_CONFIG_HOME"]);
        Assert.Equal("/dev/null", startInfo.Environment["GIT_CONFIG_GLOBAL"]);
        Assert.Equal("1", startInfo.Environment["GIT_CONFIG_NOSYSTEM"]);
        Assert.Equal(string.Empty, pairs["core.excludesFile"]);
        Assert.Equal(string.Empty, pairs["core.attributesFile"]);
    }

    // gh's start info after ApplyGhEnvironment, with XDG_CONFIG_HOME and GH_CONFIG_DIR inherited as given (null: unset).
    private static ProcessStartInfo GhAfterApply(string? configHome, string? ghConfigDirectory)
    {
        ProcessStartInfo startInfo = GhWith();
        Inherit(startInfo, ConfigHomeName, configHome);
        Inherit(startInfo, GhConfigDirectoryName, ghConfigDirectory);

        GitEnvironment.ApplyGhEnvironment(startInfo, _root);

        return startInfo;
    }

    private static void Inherit(ProcessStartInfo startInfo, string name, string? value)
    {
        if (value is null)
        {
            _ = startInfo.Environment.Remove(name);
            return;
        }

        startInfo.Environment[name] = value;
    }

    private const string ConfigHomeName = "XDG_CONFIG_HOME";

    private const string GhConfigDirectoryName = "GH_CONFIG_DIR";

    // #1446: gh's git gets no XDG_CONFIG_HOME (a git before 2.32 would read a planted $XDG_CONFIG_HOME/git/config), and gh
    // gets $XDG_CONFIG_HOME/gh as GH_CONFIG_DIR, where it read its login before; an empty inherited GH_CONFIG_DIR names
    // nothing to gh, so it is replaced. The shared environment of ApplyEnvironment is applied first.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void GhLosesTheConfigHomeAndGetsItsGhDirectoryAsGhConfigDir(string? ghConfigDirectory)
    {
        ProcessStartInfo startInfo = GhAfterApply("/outside/home/config", ghConfigDirectory);

        Assert.False(startInfo.Environment.ContainsKey(ConfigHomeName));
        Assert.Equal(Path.Join("/outside/home/config", "gh"), startInfo.Environment[GhConfigDirectoryName]);
        Assert.Equal("/dev/null", startInfo.Environment["GIT_CONFIG_GLOBAL"]);
        Assert.Equal(string.Empty, Pairs(startInfo)["core.attributesFile"]);
    }

    // A non-empty GH_CONFIG_DIR is what gh reads, whatever XDG_CONFIG_HOME says: it is kept as inherited.
    [Fact]
    public void GhKeepsAnInheritedGhConfigDir()
    {
        ProcessStartInfo startInfo = GhAfterApply("/outside/home/config", "/operator/gh");

        Assert.Equal("/operator/gh", startInfo.Environment[GhConfigDirectoryName]);
        Assert.False(startInfo.Environment.ContainsKey(ConfigHomeName));
    }

    // With no XDG_CONFIG_HOME (unset or empty) gh falls back to its platform default, which no word names: none is set.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void GhGetsNoGhConfigDirWithoutAConfigHome(string? configHome)
    {
        ProcessStartInfo startInfo = GhAfterApply(configHome, ghConfigDirectory: null);

        Assert.False(startInfo.Environment.ContainsKey(GhConfigDirectoryName));
        Assert.False(startInfo.Environment.ContainsKey(ConfigHomeName));
    }

    [Fact]
    public void AnInheritedGitConfigWordIsStrippedBeforeTheGatesOwnPairsAreSet()
    {
        ProcessStartInfo startInfo = GhWith(
            "GIT_CONFIG_COUNT", "1",
            "GIT_CONFIG_KEY_0", "core.fsmonitor",
            "GIT_CONFIG_VALUE_0", "/checkout/evil",
            "GIT_CONFIG_KEY_99", "core.pager",
            "GIT_CONFIG_PARAMETERS", "'core.fsmonitor=/checkout/evil'",
            "GIT_CONFIG_GLOBAL", "/checkout/evil-global",
            "GIT_CONFIG_SYSTEM", "/checkout/evil-system",
            "GIT_CONFIG_NOSYSTEM", "0",
            "GIT_CONFIG", "/checkout/evil-config");

        GitEnvironment.ApplyEnvironment(startInfo, _root);

        Dictionary<string, string> pairs = Pairs(startInfo);
        Assert.Equal("false", pairs["core.fsmonitor"]);
        Assert.False(startInfo.Environment.ContainsKey("GIT_CONFIG_KEY_99"));
        Assert.False(startInfo.Environment.ContainsKey("GIT_CONFIG_PARAMETERS"));
        // The two the shared environment sets itself (#1446) carry its own value, never the planted one.
        Assert.Equal("/dev/null", startInfo.Environment["GIT_CONFIG_GLOBAL"]);
        Assert.False(startInfo.Environment.ContainsKey("GIT_CONFIG_SYSTEM"));
        Assert.Equal("1", startInfo.Environment["GIT_CONFIG_NOSYSTEM"]);
        Assert.False(startInfo.Environment.ContainsKey("GIT_CONFIG"));
    }

    [Fact]
    public void ThePathOnlyChildGetsNoGitConfigWords()
    {
        ProcessStartInfo startInfo = new("/usr/bin/tar") { UseShellExecute = false };

        GitEnvironment.ApplyPath(startInfo, _root);

        Assert.False(startInfo.Environment.ContainsKey("GIT_CONFIG_COUNT"));
    }

    [Theory]
    [InlineData("Apply")]
    [InlineData("ApplyAllowingFetch")]
    public void AGitChildGetsNoGitConfigCountBecauseItTakesTheSettingsAsDashC(string method)
    {
        ProcessStartInfo startInfo = new("/usr/bin/git") { UseShellExecute = false };

        if (method is "Apply")
        {
            GitEnvironment.Apply(startInfo, _root);
        }
        else
        {
            GitEnvironment.ApplyAllowingFetch(startInfo, _root);
        }

        Assert.False(startInfo.Environment.ContainsKey("GIT_CONFIG_COUNT"));
    }
}
