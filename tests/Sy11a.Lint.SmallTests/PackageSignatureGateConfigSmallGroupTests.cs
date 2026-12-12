using System.IO.Compression;
using System.Runtime.Versioning;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1064, the small-tier rows of the arms of a package group that decide AFTER the group exists: the gate's private root
/// (the create and resolve seams point it at the row's temp tree), a verify that cannot start (a dotnet that is not
/// there), and a verify that answers (a fake dotnet script, a shell file the row writes). The group is a private method of
/// PackageSignatureTrust, so every row goes through EvaluateAsync; a group is never empty there (a candidate-less run
/// answers before any group, which PackageSignatureGroupSmallTests drives). The trusted arm needs a package whose author
/// signature is a real one, so it stays for the tier that has a real package.
/// </summary>
[UnsupportedOSPlatform("windows")]
[Collection(GateSeamScope.CollectionName)]
public sealed class PackageSignatureGateConfigSmallGroupTests : IDisposable
{
    private const string Folder = "packages/pkg.a/1.0.0/";
    private const string First = "analyzers/dotnet/cs/A.dll";
    private const string Second = "analyzers/dotnet/cs/B.dll";

    private readonly LinkedTree _tree = new();
    private readonly GateSeamScope _scope = new();

    public void Dispose()
    {
        _scope.Dispose();
        _tree.Dispose();
    }

    private TrustRoots Trust() => new(_tree.Dir("packages"), _tree.Dir("dotnet"), "10.0.0", _tree.Dir("repo"));

    // The gate's private root is a directory of the row's own tree: the create seam answers (no directory is made in the
    // user's cache), the resolve seam names the tree's directory, and the chain is the user's own 0700 one.
    private void Host()
    {
        string work = _tree.Dir("work");
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        GateNuGetConfig.CreateDirectory = _ => true;
        GateNuGetConfig.ResolvePath = _ => work;
    }

    // The package folder of NuGet's layout: two analyzer dlls and the nupkg that carries the same bytes and a signature entry.
    private (string First, string Second) Package()
    {
        string first = _tree.WriteFile(Folder + First, "first");
        string second = _tree.WriteFile(Folder + Second, "second");
        using (ZipArchive archive = ZipFile.Open(_tree.At(Folder + "pkg.a.1.0.0.nupkg"), ZipArchiveMode.Create))
        {
            foreach ((string name, string content) in new[] { (".signature.p7s", "not a real signature"), (First, "first"), (Second, "second") })
            {
                using StreamWriter writer = new(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        return (first, second);
    }

    private string FakeDotnet(string script)
    {
        string path = _tree.WriteFile("fake/dotnet", "#!/bin/sh\n" + script + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    // The one project of the run, with the given analyzers.
    private static CompiledProject[] ProjectWith(params string[] analyzers) =>
        [new CompiledProject("App", "net10.0", "app.sarif") { Analyzers = analyzers }];

    [Fact]
    public async Task EvaluateAsync_TheGateCannotOwnAPrivateDirectory_TheGroupHasNoVerdictAndTheRunAProblemAsync()
    {
        GateSeamScope.AllPathsAre(GateSeamScope.Mode0700);
        GateNuGetConfig.CreateDirectory = _ => false;
        (string first, string second) = Package();

        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(
            Trust(), FakeDotnet("exit 0"), ProjectWith(first, second), preTrustedAnalyzers: null, TestContext.Current.CancellationToken);

        Assert.NotNull(cache.GateProblem());
        Assert.False(cache.IsTrustedAnalyzer(first));
        Assert.True(cache.HasNoVerdict(first));
        Assert.True(cache.HasNoVerdict(second));
        Assert.Contains("could not own a private directory", cache.DescribeUntrusted(first, "fallback"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EvaluateAsync_TheVerifyCannotStart_TheWholeGroupHasNoVerdictAndTheRunAProblemAsync()
    {
        Host();
        (string first, string second) = Package();

        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(
            Trust(), _tree.At("no-dotnet/dotnet"), ProjectWith(first, second), preTrustedAnalyzers: null, TestContext.Current.CancellationToken);

        Assert.NotNull(cache.GateProblem());
        Assert.True(cache.HasNoVerdict(first));
        Assert.True(cache.HasNoVerdict(second));
        Assert.False(cache.IsTrustedAnalyzer(first));
        Assert.Contains("could not be started", cache.DescribeUntrusted(second, "fallback"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EvaluateAsync_TheVerifyRefusesThePackage_BothCandidatesAreUntrustedWithTheVerdictLineAsync()
    {
        Host();
        (string first, string second) = Package();

        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(
            Trust(), FakeDotnet("echo 'Package signature validation failed.'\nexit 1"), ProjectWith(first, second), preTrustedAnalyzers: null, TestContext.Current.CancellationToken);

        Assert.Null(cache.GateProblem());
        Assert.False(cache.IsTrustedAnalyzer(first));
        Assert.False(cache.IsTrustedAnalyzer(second));
        Assert.False(cache.HasNoVerdict(first));
        Assert.Contains("signature invalid (Package signature validation failed.)", cache.DescribeUntrusted(second, "fallback"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EvaluateAsync_TheVerifyFailsWithoutAVerdictLine_TheGroupHasNoVerdictAndTheRunAProblemAsync()
    {
        Host();
        (string first, string second) = Package();

        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(
            Trust(), FakeDotnet("exit 3"), ProjectWith(first, second), preTrustedAnalyzers: null, TestContext.Current.CancellationToken);

        Assert.NotNull(cache.GateProblem());
        Assert.True(cache.HasNoVerdict(first));
        Assert.True(cache.HasNoVerdict(second));
        Assert.Contains("dotnet nuget verify exited 3", cache.DescribeUntrusted(first, "fallback"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EvaluateAsync_TheVerifyAnswersButTheAuthorSignatureIsNotARealOne_BothCandidatesAreUntrustedAsync()
    {
        Host();
        (string first, string second) = Package();

        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(
            Trust(), FakeDotnet("exit 0"), ProjectWith(first, second), preTrustedAnalyzers: null, TestContext.Current.CancellationToken);

        Assert.Null(cache.GateProblem());
        Assert.False(cache.IsTrustedAnalyzer(first));
        Assert.False(cache.IsTrustedAnalyzer(second));
        Assert.False(cache.HasNoVerdict(first));
    }
}
