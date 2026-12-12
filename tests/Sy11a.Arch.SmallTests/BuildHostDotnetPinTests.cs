using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The pin of the workspace build host's <c>dotnet</c> (#1369, <see cref="BuildHostDotnetPin"/>): Roslyn starts the BuildHost by
/// the bare name <c>dotnet</c> (or <c>mono</c>), which .NET resolves in the directory of the process's executable, then the
/// current directory, then PATH. A file of either name in the first two that is not the trusted dotnet is refused; the trusted
/// one (or a link to it) ends the search. The SDK MSBuildLocator chose must lie under the trusted dotnet's own <c>sdk</c>
/// directory, through every link. Every row works on stand-in files in a temporary directory: no process is started.
/// </summary>
public sealed class BuildHostDotnetPinTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private readonly string _trustedRoot;

    private readonly string _trustedDotnet;

    private readonly string _processDirectory;

    private readonly string _currentDirectory;

    public BuildHostDotnetPinTests()
    {
        _trustedRoot = Folder("trusted");
        _trustedDotnet = _temp.WriteFile("trusted/dotnet", "trusted host");
        _ = Folder("trusted", "sdk", "11.0.100");
        _processDirectory = Folder("tool");
        _currentDirectory = Folder("repo");
    }

    // The directory at `parts` under the fixture's temporary directory, created; its full path.
    private string Folder(params string[] parts) => Directory.CreateDirectory(_temp.Combine(parts)).FullName;

    public void Dispose() => _temp.Dispose();

    private string ProcessPath => Path.Combine(_processDirectory, "sy11a-arch");

    private string Plant(string directory, string name) => _temp.WriteFile(Path.Combine(directory, name), "planted");

    // The pin's answer for the fixture's process path (or the given one) and current directory, asserted to be a refusal.
    private string Refused(string? processPath)
    {
        string? refusal = BuildHostDotnetPin.Refusal(_trustedDotnet, processPath, _currentDirectory);
        Assert.NotNull(refusal);
        return refusal;
    }

    private string Refused() => Refused(ProcessPath);

    // The control: neither directory holds either name, so PATH (the allowlisted one) answers and nothing is refused.
    [Fact]
    public void NeitherDirectoryHoldingTheName_IsNoRefusal()
        => Assert.Null(BuildHostDotnetPin.Refusal(_trustedDotnet, ProcessPath, _currentDirectory));

    [Fact]
    public void AForeignDotnetInTheCurrentDirectory_IsRefusedNamingIt()
    {
        string planted = Plant(_currentDirectory, "dotnet");

        string refusal = Refused();

        Assert.Contains("the bare name `dotnet`", refusal, StringComparison.Ordinal);
        Assert.Contains("would resolve to " + planted + " before the trusted dotnet " + _trustedDotnet, refusal, StringComparison.Ordinal);
        Assert.Contains("(#1369)", refusal, StringComparison.Ordinal);
    }

    // No process path (a host that reports none) leaves the current directory as the first place searched.
    [Fact]
    public void AForeignDotnetInTheCurrentDirectory_IsRefusedWithNoProcessPath()
    {
        string planted = Plant(_currentDirectory, "dotnet");

        string refusal = Refused(processPath: null);

        Assert.Contains(planted, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void AForeignDotnetInTheProcessDirectory_IsRefusedNamingIt()
    {
        string planted = Plant(_processDirectory, "dotnet");

        string refusal = Refused();

        Assert.Contains("would resolve to " + planted, refusal, StringComparison.Ordinal);
    }

    // The process directory is searched first: a foreign dotnet there is refused even when the current directory holds a
    // link to the trusted one.
    [Fact]
    public void AForeignDotnetInTheProcessDirectory_WinsOverATrustedLinkInTheCurrentDirectory()
    {
        string planted = Plant(_processDirectory, "dotnet");
        TestLinks.FileLink(Path.Combine(_currentDirectory, "dotnet"), _trustedDotnet);

        string refusal = Refused();

        Assert.Contains(planted, refusal, StringComparison.Ordinal);
    }

    // The tool runs on the trusted dotnet itself (`dotnet Sy11a.Arch.dll`): its directory answers first, so a dotnet planted
    // in the current directory is never reached.
    [Fact]
    public void TheTrustedDotnetInTheProcessDirectory_PassesDespiteAPlantedOneInTheCurrentDirectory()
    {
        _ = Plant(_currentDirectory, "dotnet");

        Assert.Null(BuildHostDotnetPin.Refusal(_trustedDotnet, _trustedDotnet, _currentDirectory));
    }

    [Fact]
    public void ALinkToTheTrustedDotnet_Passes()
    {
        TestLinks.FileLink(Path.Combine(_currentDirectory, "dotnet"), _trustedDotnet);

        Assert.Null(BuildHostDotnetPin.Refusal(_trustedDotnet, ProcessPath, _currentDirectory));
    }

    // A link that leaves the trusted dotnet (to another file of the same name) is not the trusted one.
    [Fact]
    public void ALinkToAnotherDotnet_IsRefused()
    {
        string other = _temp.WriteFile("other/dotnet", "another host");
        TestLinks.FileLink(Path.Combine(_currentDirectory, "dotnet"), other);

        _ = Refused();
    }

    [Theory]
    [InlineData("current")]
    [InlineData("process")]
    public void AnyMono_IsRefusedNamingIt(string where)
    {
        string directory = where is "current" ? _currentDirectory : _processDirectory;
        string planted = Plant(directory, "mono");

        string refusal = Refused();

        Assert.Contains("the bare name `mono`", refusal, StringComparison.Ordinal);
        Assert.Contains("would resolve to " + planted, refusal, StringComparison.Ordinal);
    }

    // mono has no trusted copy: one beside the trusted dotnet itself is refused too, and a link to the trusted dotnet named
    // mono is no exception.
    [Fact]
    public void AMonoBesideTheTrustedDotnet_IsRefused()
    {
        string mono = Plant(_trustedRoot, "mono");

        string refusal = Refused(_trustedDotnet);

        Assert.Contains(mono, refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void AMonoLinkedToTheTrustedDotnet_IsRefused()
    {
        TestLinks.FileLink(Path.Combine(_currentDirectory, "mono"), _trustedDotnet);

        _ = Refused();
    }

    // ---- SdkRefusal

    [Fact]
    public void AnSdkUnderTheTrustedSdkDirectory_Passes()
        => Assert.Null(BuildHostDotnetPin.SdkRefusal(_temp.Combine("trusted", "sdk", "11.0.100"), _trustedDotnet));

    // The trusted dotnet reached through a link: its real directory's sdk folder is the one compared.
    [Fact]
    public void AnSdkUnderTheTrustedSdkDirectory_PassesWhenTheTrustedDotnetIsALink()
    {
        string link = _temp.Combine("bin", "dotnet");
        TestLinks.FileLink(link, _trustedDotnet);

        Assert.Null(BuildHostDotnetPin.SdkRefusal(_temp.Combine("trusted", "sdk", "11.0.100"), link));
    }

    [Fact]
    public void AnSdkOutsideTheTrustedSdkDirectory_IsRefusedNamingBoth()
    {
        string other = Directory.CreateDirectory(_temp.Combine("other", "sdk", "11.0.100")).FullName;

        string? refusal = BuildHostDotnetPin.SdkRefusal(other, _trustedDotnet);

        Assert.NotNull(refusal);
        // The trusted side is named by its real path, which a linked temporary folder would spell differently: its tail is pinned.
        Assert.StartsWith("the SDK MSBuildLocator chose (" + other + ") is not under the trusted dotnet's sdk directory (", refusal, StringComparison.Ordinal);
        Assert.Contains(Path.Combine("trusted", "sdk") + "); the workspace build host would start another dotnet", refusal, StringComparison.Ordinal);
        Assert.Contains("(#1369)", refusal, StringComparison.Ordinal);
    }

    // The trusted root itself (not its sdk folder) is outside: the comparison is against `<root>/sdk`.
    [Fact]
    public void TheTrustedRootItself_IsRefused()
        => Assert.NotNull(BuildHostDotnetPin.SdkRefusal(_trustedRoot, _trustedDotnet));

    // A sibling whose name only starts with `sdk` is not under it.
    [Fact]
    public void ASiblingSharingTheSdkPrefix_IsRefused()
    {
        string sibling = Directory.CreateDirectory(_temp.Combine("trusted", "sdk-other", "11.0.100")).FullName;

        Assert.NotNull(BuildHostDotnetPin.SdkRefusal(sibling, _trustedDotnet));
    }

    // A link inside the trusted sdk folder that leads out of it: the real path decides, not the spelling.
    [Fact]
    public void AnSdkReachedThroughALinkOutOfTheTrustedSdkDirectory_IsRefused()
    {
        string other = Directory.CreateDirectory(_temp.Combine("other", "sdk", "11.0.100")).FullName;
        string link = _temp.Combine("trusted", "sdk", "linked");
        TestLinks.Dir(link, other);

        string? refusal = BuildHostDotnetPin.SdkRefusal(link, _trustedDotnet);

        Assert.NotNull(refusal);
        Assert.Contains("(" + link + ")", refusal, StringComparison.Ordinal);
    }

    // The reverse: a link outside that leads into the trusted sdk folder passes.
    [Fact]
    public void AnSdkReachedThroughALinkIntoTheTrustedSdkDirectory_Passes()
    {
        string link = _temp.Combine("elsewhere", "sdk");
        TestLinks.Dir(link, _temp.Combine("trusted", "sdk", "11.0.100"));

        Assert.Null(BuildHostDotnetPin.SdkRefusal(link, _trustedDotnet));
    }
}
