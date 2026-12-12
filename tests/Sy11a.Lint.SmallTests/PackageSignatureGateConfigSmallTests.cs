using System.Runtime.Versioning;
using System.Xml.Linq;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1064, the small-tier half of the gate-config rows: the ancestor-config backstop and the gate's own config, driven through
/// the stat and host seams of GateNuGetConfig over a temp tree (no process, no package, no environment). The stat seam
/// answers for every path, so the ownership of the chain is the shape a row hands over and not the host's.
/// </summary>
[UnsupportedOSPlatform("windows")]
[Collection(GateSeamScope.CollectionName)]
public sealed class PackageSignatureGateConfigSmallTests : IDisposable
{
    private const string Check = "the gate's private root check";

    private readonly LinkedTree _tree = new();
    private readonly GateSeamScope _scope = new();

    public void Dispose()
    {
        _scope.Dispose();
        _tree.Dispose();
    }

    private string ConfigRoot(out string parent)
    {
        parent = _tree.Dir("work");
        return _tree.Dir("work/root");
    }

    [Fact]
    public void AncestorConfig_NoConfigAboveTheRoot_AnswersNone()
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        string root = ConfigRoot(out _);

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.None, answer.Verdict);
        Assert.Null(answer.Path);
        Assert.Null(answer.Message);
    }

    [Theory]
    [InlineData("nuget.config")]
    [InlineData("NuGet.config")]
    [InlineData("NuGet.Config")]
    public void AncestorConfig_TheUsersOwnConfigInAPrivateDirectory_IsAllowedWhateverTheCasing(string name)
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        string root = ConfigRoot(out _);
        string config = _tree.WriteFile("work/" + name, "<configuration />");

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Allowed, answer.Verdict);
        Assert.Equal(config, answer.Path);
        Assert.Null(answer.Message);
    }

    [Fact]
    public void AncestorConfig_AConfigInADirectoryOthersCanWrite_IsRefusedNamingFileAndDirectory()
    {
        string root = ConfigRoot(out string parent);
        string config = _tree.WriteFile("work/nuget.config", "<configuration />");
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0777);

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Refused, answer.Verdict);
        Assert.Equal(config, answer.Path);
        Assert.Contains($"{config} stands in {parent}, which another account can write to", answer.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AncestorConfig_AConfigInAGroupWritableDirectoryOfAForeignGroup_IsRefused()
    {
        string root = ConfigRoot(out _);
        _ = _tree.WriteFile("work/nuget.config", "<configuration />");
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0775);

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Refused, answer.Verdict);
        Assert.Contains("which another account can write to", answer.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AncestorConfig_AConfigInADirectoryWhoseModeCannotBeRead_IsRefused()
    {
        string root = ConfigRoot(out string parent);
        _ = _tree.WriteFile("work/nuget.config", "<configuration />");
        GateSeamScope.Stat(_ => null);

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Refused, answer.Verdict);
        Assert.Contains($"stands in {parent}, whose mode cannot be read", answer.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AncestorConfig_AHostThatCannotReadOwnership_IsRefusedWithTheLimitation()
    {
        string root = ConfigRoot(out _);
        _ = _tree.WriteFile("work/nuget.config", "<configuration />");
        GateSeamScope.HostLimitation(check => $"{check} cannot run on this host");

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Refused, answer.Verdict);
        Assert.Equal($"{Check} cannot run on this host", answer.Message);
    }

    [Fact]
    public void AncestorConfig_AConfigOfAnotherAccountInAPrivateDirectory_IsRefusedAsNotTheUsersOwn()
    {
        string root = ConfigRoot(out _);
        string config = _tree.WriteFile("work/nuget.config", "<configuration />");
        GateSeamScope.Stat(path => path == config
            ? (GateSeamScope.Stranger, GateSeamScope.ForeignGid, GateSeamScope.Mode0700)
            : (GateSeamScope.Me, GateSeamScope.ForeignGid, GateSeamScope.Mode0700));

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Refused, answer.Verdict);
        Assert.Contains($"{config} belongs to another account", answer.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AncestorConfig_AConfigWhoseOwnerCannotBeRead_IsRefusedAsAnUnknownOwner()
    {
        string root = ConfigRoot(out _);
        string config = _tree.WriteFile("work/nuget.config", "<configuration />");
        GateSeamScope.Stat(path => path == config ? null : (GateSeamScope.Me, GateSeamScope.ForeignGid, GateSeamScope.Mode0700));

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Refused, answer.Verdict);
        Assert.Contains($"{config} could not be read for its owner", answer.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AncestorConfig_ARootOwnedConfig_IsAllowed()
    {
        string root = ConfigRoot(out _);
        string config = _tree.WriteFile("work/nuget.config", "<configuration />");
        GateSeamScope.Stat(path => path == config
            ? (0, GateSeamScope.ForeignGid, GateSeamScope.Mode0700)
            : (GateSeamScope.Me, GateSeamScope.ForeignGid, GateSeamScope.Mode0700));

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Allowed, GateNuGetConfig.AncestorConfig(root).Verdict);
    }

    [Theory]
    [InlineData("this is not xml <<<", "is not well-formed XML")]
    [InlineData("<settings />", "its root element is not 'configuration'")]
    public void AncestorConfig_TheUsersOwnConfigNuGetCannotRead_IsUnreadableAndNamesTheFile(string content, string problem)
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        string root = ConfigRoot(out _);
        string config = _tree.WriteFile("work/nuget.config", content);

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Unreadable, answer.Verdict);
        Assert.Equal(config, answer.Path);
        Assert.Contains($"the nuget.config at {config}", answer.Message, StringComparison.Ordinal);
        Assert.Contains(problem, answer.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AncestorConfig_TheUsersOwnConfigWithNoReadPermission_IsUnreadable()
    {
        Assert.SkipWhen(GateSeamScope.Me is 0, "root reads a file whatever its mode");
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        string root = ConfigRoot(out _);
        string config = _tree.WriteFile("work/nuget.config", "<configuration />");
        File.SetUnixFileMode(config, UnixFileMode.None);

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Unreadable, answer.Verdict);
        Assert.Contains("cannot be read; fix it or remove it", answer.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AncestorConfig_ARootThatCannotBeResolved_IsUnresolvedAndNamesTheRoot()
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        string cyclic = _tree.Cycle("loop") + "/root";

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(cyclic);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Unresolved, answer.Verdict);
        Assert.Null(answer.Path);
        Assert.Contains($"the gate's own working root {cyclic} cannot be resolved", answer.Message, StringComparison.Ordinal);
    }

    // NuGet reads every config of the chain, so the walk goes on past the user's own one and judges the next.
    [Fact]
    public void AncestorConfig_AnOwnConfigBelowAnUnsafeOne_StillRefusesWithTheHigherFile()
    {
        string root = ConfigRoot(out _);
        _ = _tree.WriteFile("work/nuget.config", "<configuration />");
        string higher = _tree.WriteFile("nuget.config", "<configuration />");
        GateSeamScope.Stat(path => path == _tree.Root
            ? (GateSeamScope.Me, GateSeamScope.ForeignGid, GateSeamScope.Mode0777)
            : (GateSeamScope.Me, GateSeamScope.ForeignGid, GateSeamScope.Mode0700));

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Refused, answer.Verdict);
        Assert.Equal(higher, answer.Path);
    }

    [Fact]
    public void AncestorConfig_TwoOwnConfigsInTheChain_AnswerAllowedWithTheHigherFile()
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        string root = ConfigRoot(out _);
        _ = _tree.WriteFile("work/nuget.config", "<configuration />");
        string higher = _tree.WriteFile("nuget.config", "<configuration />");

        GateNuGetConfig.AncestorConfigAnswer answer = GateNuGetConfig.AncestorConfig(root);

        Assert.Equal(GateNuGetConfig.AncestorConfigVerdict.Allowed, answer.Verdict);
        Assert.Equal(higher, answer.Path);
    }

    // ---- the gate's own config ----

    [Fact]
    public void Write_AWritableDirectory_WritesTheAcceptModeConfigAndTruncatesAStaleOne()
    {
        string directory = _tree.Dir("work");
        _ = _tree.WriteFile("work/nuget.config", new string('x', 4096));

        string? path = GateNuGetConfig.Write(directory);

        Assert.Equal(directory + "/nuget.config", path);
        XElement add = Assert.Single(XDocument.Load(path!).Descendants("add"));
        Assert.Equal("signatureValidationMode", add.Attribute("key")?.Value);
        Assert.Equal("accept", add.Attribute("value")?.Value);
    }

    [Fact]
    public void Write_ADirectoryThatDoesNotExist_AnswersNull() => Assert.Null(GateNuGetConfig.Write(_tree.At("no/such/directory")));

    [Fact]
    public void Write_ADirectoryWhereTheConfigNameIsTakenByADirectory_AnswersNull()
    {
        string directory = _tree.Dir("work");
        _ = _tree.Dir("work/nuget.config");

        Assert.Null(GateNuGetConfig.Write(directory));
    }
}
