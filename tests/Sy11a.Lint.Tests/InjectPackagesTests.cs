using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The verification half of InjectPackages (R-023, decision 6): the five closure packages in a temp packages folder are
/// hashed file by file, copied to the run's policy directory, and only a package that passed everything is handed over.
/// </summary>
public sealed class InjectPackagesTests(PackedPolicy policy) : IDisposable
{
    private const string Meziantou = "meziantou.analyzer";
    private const string Roslynator = "roslynator.analyzers";
    private const string Threading = "microsoft.visualstudio.threading.analyzers";
    private const string BannedApi = "microsoft.codeanalysis.bannedapianalyzers";

    private static readonly string[] _allIds = [BannedApi, Meziantou, Threading, Roslynator, PolicyRoot.PolicyId];

    private readonly List<PolicyRoot> _roots = [];

    public void Dispose()
    {
        foreach (PolicyRoot root in _roots)
        {
            root.Dispose();
        }
    }

    private PolicyRoot NewRoot()
    {
        PolicyRoot root = PolicyRoot.Create(policy);
        _roots.Add(root);
        return root;
    }

    private static void AssertNoProblems(PolicyResolution resolution)
        => Assert.True(resolution.Problems.Count is 0, string.Join(Environment.NewLine, resolution.Problems.Select(p => $"{p.Id}: {p.Message}")));

    private static string[] HandedOver(PolicyResolution resolution)
        => [.. resolution.Packages.Select(p => p.Package.Id).Order(StringComparer.Ordinal)];

    // The package is not in the hand-over, whatever happens to the others.
    private static void AssertNotHandedOver(PolicyResolution resolution, string id)
        => Assert.DoesNotContain(resolution.Packages, p => p.Package.Id == id);

    private static void AssertOnlyTrustProblems(PolicyResolution resolution, string idInMessage, string text)
    {
        Assert.NotEmpty(resolution.Problems);
        Assert.All(resolution.Problems, p => Assert.Equal("SY-TRUST", p.Id));
        Assert.Contains(resolution.Problems, p => p.Message.Contains(idInMessage, StringComparison.Ordinal) && p.Message.Contains(text, StringComparison.Ordinal));
    }

    private static string FirstDll(PolicyRoot root, string id)
        => root.Files(id, "analyzers").First(f => f.EndsWith(".dll", StringComparison.Ordinal));

    // Resolves a fresh root; the copy of sourceOf(root) in the package's folder is listed in the hand-over and has the source's bytes.
    private async Task<(PolicyResolution Resolution, string Copy)> ResolveAndAssertCopiedWithTheSourceBytesAsync(
        string id, string folder, Func<PolicyRoot, string> sourceOf, Func<ResolvedPackage, IReadOnlyList<string>> listed)
    {
        PolicyRoot root = NewRoot();
        string source = sourceOf(root);

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        ResolvedPackage package = resolution.Packages.Single(p => p.Package.Id == id);
        string relative = Path.GetRelativePath(Path.Combine(root.PackageDirectory(id), folder), source);
        string copy = Path.Combine(package.PackageDirectory, folder, relative);
        Assert.Contains(listed(package), f => string.Equals(f, copy, StringComparison.Ordinal));
        Assert.Equal(await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken), await File.ReadAllBytesAsync(copy, TestContext.Current.CancellationToken));
        return (resolution, copy);
    }

    [Fact]
    public async Task AllGood_HasNoProblemsAndHandsOverAllFivePackagesAsync()
    {
        PolicyRoot root = NewRoot();

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertNoProblems(resolution);
        Assert.Equal(_allIds.Order(StringComparer.Ordinal), HandedOver(resolution), StringComparer.Ordinal);
    }

    [Fact]
    public async Task AllGood_HandedOverPathsAreAllCopiesUnderTheRunPolicyDirectoryAsync()
    {
        PolicyRoot root = NewRoot();
        string policyPrefix = root.PolicyDirectory + Path.DirectorySeparatorChar;
        string packagesPrefix = root.PackagesRoot + Path.DirectorySeparatorChar;

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertNoProblems(resolution);
        foreach (ResolvedPackage package in resolution.Packages)
        {
            string[] paths = [package.PackageDirectory, .. package.AnalyzerDlls, .. package.BuildTransitiveFiles];
            Assert.All(paths, path =>
            {
                string full = Path.GetFullPath(path);
                Assert.StartsWith(policyPrefix, full + Path.DirectorySeparatorChar, StringComparison.Ordinal);
                Assert.DoesNotContain(packagesPrefix, full, StringComparison.Ordinal);
            });
            Assert.All([.. package.AnalyzerDlls, .. package.BuildTransitiveFiles], path => Assert.True(File.Exists(path), path));

            int expectedAnalyzers = root.Closure.ExpectedHashes.Keys.Count(k => k.StartsWith($"dll {package.Package.Id} ", StringComparison.Ordinal));
            Assert.Equal(expectedAnalyzers, package.AnalyzerDlls.Count);
            int expectedBuildTransitive = root.Closure.ExpectedHashes.Keys.Count(k => k.StartsWith($"file {package.Package.Id} ", StringComparison.Ordinal));
            Assert.Equal(expectedBuildTransitive, package.BuildTransitiveFiles.Count);
            Assert.Equal(package.Package.Id == PolicyRoot.PolicyId, expectedBuildTransitive > 0);
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task AllGood_CopiesAreReadOnlyAndThePolicyDirectoryIsOwnerOnlyAsync()
    {
        PolicyRoot root = NewRoot();

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertNoProblems(resolution);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(root.PolicyDirectory));
        foreach (string file in resolution.Packages.SelectMany(p => (IEnumerable<string>)[.. p.AnalyzerDlls, .. p.BuildTransitiveFiles]))
        {
            Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(file));
            Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly), file);
        }
    }

    [Fact]
    public async Task AllGood_CopiesHaveTheBytesOfTheSourcesAsync()
        => _ = await ResolveAndAssertCopiedWithTheSourceBytesAsync(Meziantou, "analyzers", root => FirstDll(root, Meziantou), p => p.AnalyzerDlls);

    [Fact]
    public async Task TamperedAnalyzerDll_IsATrustProblemAndThePackageIsNotHandedOverAsync()
    {
        PolicyRoot root = NewRoot();
        string dll = FirstDll(root, Meziantou);
        await RealPackages.TamperAsync(dll);

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertOnlyTrustProblems(resolution, Meziantou, "hash mismatch");
        AssertNotHandedOver(resolution, Meziantou);
    }

    [Fact]
    public async Task TamperedAnalyzerDllOfThePolicyPackage_IsATrustProblemAsync()
    {
        PolicyRoot root = NewRoot();
        await RealPackages.TamperAsync(FirstDll(root, PolicyRoot.PolicyId));

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertOnlyTrustProblems(resolution, PolicyRoot.PolicyId, "hash mismatch");
        AssertNotHandedOver(resolution, PolicyRoot.PolicyId);
    }

    [Fact]
    public async Task MissingAnalyzerDll_IsATrustProblemAsync()
    {
        PolicyRoot root = NewRoot();
        File.Delete(FirstDll(root, Roslynator));

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertOnlyTrustProblems(resolution, Roslynator, "missing on disk");
        AssertNotHandedOver(resolution, Roslynator);
    }

    [Theory]
    [InlineData(Meziantou, "analyzers/Extra.txt")]
    [InlineData(Meziantou, "analyzers/dotnet/roslyn4.x/cs/Evil.dll")]
    [InlineData(PolicyRoot.PolicyId, "analyzers/dotnet/cs/Evil.dll")]
    [InlineData(PolicyRoot.PolicyId, "buildTransitive/Evil.targets")]
    public async Task ExtraFile_IsATrustProblemAndThePackageIsNotHandedOverAsync(string id, string relativePath)
    {
        PolicyRoot root = NewRoot();
        string extra = Path.Combine(root.PackageDirectory(id), relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(extra)!);
        await File.WriteAllTextAsync(extra, "extra", TestContext.Current.CancellationToken);

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertOnlyTrustProblems(resolution, id, "not in the embedded set");
        Assert.Contains(resolution.Problems, p => p.Message.Contains(Path.GetFileName(relativePath), StringComparison.Ordinal));
        AssertNotHandedOver(resolution, id);
    }

    // #1221: a file name enumerated from the writable packages folder reaches the message neutralised.
    [Fact]
    public async Task ExtraFileNamedWithALineBreakAndABacktick_IsReportedEscapedAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break is not valid in a Windows file name");
        PolicyRoot root = NewRoot();
        string extra = Path.Combine(root.PackageDirectory(Meziantou), "analyzers", "Ex\n`tra.txt");
        await File.WriteAllTextAsync(extra, "extra", TestContext.Current.CancellationToken);

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        ToolProblem problem = Assert.Single(resolution.Problems, p => p.Message.Contains("not in the embedded set", StringComparison.Ordinal));
        Assert.Contains("Ex\\u000A\\u0060tra.txt: not in the embedded set", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', problem.Message);
        Assert.DoesNotContain('`', problem.Message);
    }

    [Fact]
    public async Task TamperedBuildTransitiveFile_IsATrustProblemAsync()
    {
        PolicyRoot root = NewRoot();
        string targets = Path.Combine(root.PackageDirectory(PolicyRoot.PolicyId), "buildTransitive", "Sy11a.Analyzers.targets");
        await File.AppendAllTextAsync(targets, "<!-- tampered -->", TestContext.Current.CancellationToken);

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertOnlyTrustProblems(resolution, PolicyRoot.PolicyId, "hash mismatch");
        Assert.Contains(resolution.Problems, p => p.Message.Contains("Sy11a.Analyzers.targets", StringComparison.Ordinal));
        AssertNotHandedOver(resolution, PolicyRoot.PolicyId);
    }

    [Fact]
    public async Task MissingBuildTransitiveFile_IsATrustProblemAsync()
    {
        PolicyRoot root = NewRoot();
        File.Delete(Path.Combine(root.PackageDirectory(PolicyRoot.PolicyId), "buildTransitive", "Sy11a.Analyzers.props"));

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertOnlyTrustProblems(resolution, PolicyRoot.PolicyId, "missing on disk");
        AssertNotHandedOver(resolution, PolicyRoot.PolicyId);
    }

    // #1368 C1: the precompiled Sy11aComputeGeneratedCodeLines ships in buildTransitive next to the targets that load it from
    // $(MSBuildThisFileDirectory), so the profile-mode copy must carry it, hashed like the folder's other files.
    // Sy11a.Metrics.dll, the task's one Sy11a dependency, is resolved by MSBuild from the task's own directory, so it is
    // copied beside it the same way.
    [Theory]
    [InlineData(TasksDllName)]
    [InlineData(MetricsDllName)]
    public async Task AllGood_TheTaskDllAndItsMetricsDllAreCopiedNextToTheTargetsWithTheSourceBytesAsync(string dll)
    {
        (PolicyResolution resolution, string copy) = await ResolveAndAssertCopiedWithTheSourceBytesAsync(
            PolicyRoot.PolicyId, "buildTransitive", root => BuildTransitiveDll(root, dll), p => p.BuildTransitiveFiles);

        AssertNoProblems(resolution);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(copy)!, "Sy11a.Analyzers.targets")), copy);
    }

    [Theory]
    [InlineData(TasksDllName, true, "hash mismatch")]
    [InlineData(TasksDllName, false, "missing on disk")]
    [InlineData(MetricsDllName, true, "hash mismatch")]
    [InlineData(MetricsDllName, false, "missing on disk")]
    public async Task ATamperedOrMissingTaskOrMetricsDll_IsATrustProblemAndThePolicyPackageIsNotHandedOverAsync(string dll, bool tamper, string text)
    {
        PolicyRoot root = NewRoot();
        if (tamper)
        {
            await RealPackages.TamperAsync(BuildTransitiveDll(root, dll));
        }
        else
        {
            File.Delete(BuildTransitiveDll(root, dll));
        }

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertOnlyTrustProblems(resolution, "buildTransitive/" + dll, text);
        AssertNotHandedOver(resolution, PolicyRoot.PolicyId);
    }

    private const string TasksDllName = "Sy11a.Analyzers.Tasks.dll";

    private const string MetricsDllName = "Sy11a.Metrics.dll";

    private static string BuildTransitiveDll(PolicyRoot root, string dll)
        => Path.Combine(root.PackageDirectory(PolicyRoot.PolicyId), "buildTransitive", dll);

    [Fact]
    public async Task PackageDirectoryThatIsASymlinkOutsideThePackagesRoot_IsATrustProblemAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a symlink needs a privilege on Windows.");
        PolicyRoot root = NewRoot();
        string packageDirectory = root.PackageDirectory(Roslynator);
        string outside = Path.Combine(root.BaseDirectory, "outside", Roslynator);
        ToolHarness.CopyDirectory(packageDirectory, outside);
        Directory.Delete(packageDirectory, recursive: true);
        _ = Directory.CreateSymbolicLink(packageDirectory, outside);

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertOnlyTrustProblems(resolution, Roslynator, "not under the trust packages root");
        AssertNotHandedOver(resolution, Roslynator);
        Assert.False(Directory.Exists(Path.Combine(root.PolicyDirectory, Roslynator)), "nothing of the foreign package may be copied.");
    }

    [Fact]
    public async Task EditOfNupkgMetadataAlone_ChangesNothingAsync()
    {
        PolicyRoot root = NewRoot();
        string metadata = Path.Combine(root.PackageDirectory(Meziantou), ".nupkg.metadata");
        Assert.SkipWhen(!File.Exists(metadata), "the cached package has no .nupkg.metadata.");
        await File.WriteAllTextAsync(metadata, /*lang=json,strict*/ """{"version":2,"contentHash":"tampered==","source":"https://evil.example/v3/index.json"}""", TestContext.Current.CancellationToken);

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertNoProblems(resolution);
        Assert.Equal(_allIds.Order(StringComparer.Ordinal), HandedOver(resolution), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(Threading)]
    [InlineData(BannedApi)]
    public async Task MicrosoftPackageWithoutAnAuthorSignature_IsATrustProblemAsync(string id)
    {
        PolicyRoot root = NewRoot();
        string version = root.Closure.Packages.Single(p => p.Id == id).Version;
        string nupkg = Path.Combine(root.PackageDirectory(id), $"{id}.{version}.nupkg");
        Assert.SkipWhen(!File.Exists(nupkg), $"{nupkg} is not in the NuGet cache.");
        RealPackages.RemoveEntry(nupkg, ".signature.p7s");

        PolicyResolution resolution = await InjectPackages.ResolveAsync(root.Closure, root.Trust, RealPackages.RealDotnet(), root.RunDirectory, TestContext.Current.CancellationToken);

        AssertOnlyTrustProblems(resolution, id, "no author signature");
        AssertNotHandedOver(resolution, id);
    }
}
