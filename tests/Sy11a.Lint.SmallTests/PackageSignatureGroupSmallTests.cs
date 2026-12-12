using System.Runtime.Versioning;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1064, the small-tier half of the package-group rows: the arms of EvaluateAsync that decide BEFORE a package group is
/// evaluated (invalid trust roots, no dotnet path, no candidate, an id outside the plain alphabet). A group that reaches the
/// gate's private root reads the environment (XDG_CACHE_HOME) and creates a directory in the user's cache, which a small row
/// may not do, so the group's own branches stay for the split round.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class PackageSignatureGroupSmallTests : IDisposable
{
    private const string Relative = "analyzers/dotnet/cs/A.dll";

    private readonly LinkedTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private TrustRoots Trust() => new(_tree.Dir("packages"), _tree.Dir("dotnet"), "10.0.0", _tree.Dir("repo"));

    private string MissingDotnet => _tree.At("no-dotnet/dotnet");

    // The one project of the run, with the given analyzers.
    private static CompiledProject[] ProjectWith(params string[] analyzers) =>
        [new CompiledProject("App", "net10.0", "app.sarif") { Analyzers = analyzers }];

    [Fact]
    public async Task EvaluateAsync_NoAnalyzerOfTheCandidateShape_AnswersACacheWithNoProblemAndNoTrustAsync()
    {
        string notACandidate = _tree.WriteFile("packages/pkg.a/1.0.0/lib/A.dll", "x");

        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(Trust(), MissingDotnet, ProjectWith(notACandidate), preTrustedAnalyzers: null, TestContext.Current.CancellationToken);

        Assert.Null(cache.GateProblem());
        Assert.False(cache.IsTrustedAnalyzer(notACandidate));
    }

    [Fact]
    public async Task EvaluateAsync_TrustRootsThatAreNotValid_AnswerACacheWithNoProblemAndNoTrustAsync()
    {
        string dll = _tree.WriteFile($"packages/pkg.a/1.0.0/{Relative}", "x");
        TrustRoots invalid = new(string.Empty, string.Empty, sdkVersion: null);

        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(invalid, MissingDotnet, ProjectWith(dll), preTrustedAnalyzers: null, TestContext.Current.CancellationToken);

        Assert.Null(cache.GateProblem());
        Assert.False(cache.IsTrustedAnalyzer(dll));
    }

    [Fact]
    public async Task EvaluateAsync_NoDotnetPath_RunsNoVerificationAndAnswersNoProblemAsync()
    {
        string dll = _tree.WriteFile($"packages/pkg.a/1.0.0/{Relative}", "x");

        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(Trust(), string.Empty, ProjectWith(dll), preTrustedAnalyzers: null, TestContext.Current.CancellationToken);

        Assert.Null(cache.GateProblem());
        Assert.False(cache.IsTrustedAnalyzer(dll));
    }

    [Fact]
    public async Task EvaluateAsync_APackageIdOutsideThePlainAlphabet_IsRefusedBeforeAnyWorkAsync()
    {
        string dll = _tree.WriteFile($"packages/pkg a/1.0.0/{Relative}", "x");

        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(Trust(), MissingDotnet, ProjectWith(dll), preTrustedAnalyzers: null, TestContext.Current.CancellationToken);

        Assert.False(cache.IsTrustedAnalyzer(dll));
        Assert.Contains("(package pkg a 1.0.0: invalid package id)", cache.DescribeUntrusted(dll, "fallback"), StringComparison.Ordinal);
        Assert.Null(cache.GateProblem());
        Assert.False(cache.HasNoVerdict(dll));
    }
}
