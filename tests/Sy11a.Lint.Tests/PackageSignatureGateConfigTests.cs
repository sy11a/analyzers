using System.Reflection;
using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1064: the signature verification answers to the nuget.config the gate wrote and to nothing above its temp root, and a
/// verify that cannot answer is the gate's failure (SY-TRUST, exit 2), never a "signature invalid" verdict. The gate's temp
/// root is a fresh directory under <see cref="Path.GetTempPath"/>, so the planted-ancestor rows point TMPDIR at a directory
/// of their own and plant the config there, in the parent of the root.
/// </summary>
// TMPDIR is changed for the process, which every child started meanwhile inherits; a collection that disables
// parallelization keeps it away from other tests.
[UnsupportedOSPlatform("windows")]
[Collection(PackageSignatureGateConfigTests.SerialName)]
public sealed class PackageSignatureGateConfigTests : IDisposable
{
    public const string SerialName = "PackageSignatureGateConfig";

    [CollectionDefinition(SerialName, DisableParallelization = true)]
    public sealed class Serial;

    private const string SignatureInvalid = "signature invalid";

    private readonly SignedPackageRepo _packages = new();

    public void Dispose() => _packages.Dispose();

    // The directory the gate's temp root is created in: the parent the planted config lands in.
    private string NewTempParent()
    {
        string parent = Path.Combine(_packages.Scratch, "tmp");
        _ = Directory.CreateDirectory(parent);
        return parent;
    }

    // What stands in the directory besides NuGet's own per-user lock scratch ("NuGetScratch<user>"), which any dotnet
    // child makes in its temp directory.
    private static string[] OwnEntries(string directory)
        => [.. Directory.GetFileSystemEntries(directory).Where(e => !Path.GetFileName(e).StartsWith("NuGetScratch", StringComparison.Ordinal))];

    // ---- a planted ancestor nuget.config does not change the verdict ----

    [Fact]
    public async Task InvalidNuGetConfigInTheParentOfTheTempRoot_DoesNotChangeTheVerdictOfAGoodPackageAsync()
    {
        RealPackage package = RealPackages.RequireReal(RealPackages.MicrosoftIds, "Microsoft");
        string dotnet = RealPackages.RealDotnet();
        string dll = await _packages.InstallAsync(package);
        string parent = NewTempParent();
        // The incident's own shape: not XML at all.
        await File.WriteAllTextAsync(Path.Combine(parent, "nuget.config"), "this is not xml <<<", TestContext.Current.CancellationToken);

        using EnvironmentScope scope = new(("TMPDIR", parent));
        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(dotnet, dll);

        Assert.True(cache.IsTrustedAnalyzer(dll));
        Assert.Null(cache.GateProblem());
    }

    [Fact]
    public async Task CraftedNuGetConfigInTheParentOfTheTempRoot_DoesNotChangeTheVerdictOfAGoodPackageAsync()
    {
        RealPackage package = RealPackages.RequireReal(RealPackages.MicrosoftIds, "Microsoft");
        string dotnet = RealPackages.RealDotnet();
        string dll = await _packages.InstallAsync(package);
        string parent = NewTempParent();
        // A trusted signer nobody owns, the strictest validation mode and a package source that cannot be reached.
        await File.WriteAllTextAsync(Path.Combine(parent, "nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="bogus" value="https://nuget.invalid/v3/index.json" />
              </packageSources>
              <config>
                <add key="signatureValidationMode" value="require" />
              </config>
              <trustedSigners>
                <author name="nobody">
                  <certificate fingerprint="0000000000000000000000000000000000000000000000000000000000000000" hashAlgorithm="SHA256" allowUntrustedRoot="false" />
                </author>
              </trustedSigners>
            </configuration>
            """, TestContext.Current.CancellationToken);

        using EnvironmentScope scope = new(("TMPDIR", parent));
        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(dotnet, dll);

        Assert.True(cache.IsTrustedAnalyzer(dll));
        Assert.Null(cache.GateProblem());
    }

    // ---- the packages-root probe runs from the gate's own root, never from the temp directory ----

    // The root is not observable from outside, so the rows pin what the move guarantees: the temp directory is left
    // untouched (the probe made nothing in it), a config planted in it does not answer the probe, and the resolved
    // packages root is the one the same resolve gives with nothing planted.
    [Fact]
    public async Task PackagesRootProbe_IsNotAnsweredByAConfigPlantedInTheTempDirectoryAsync()
    {
        string repository = _packages.Repo.Root;
        string clean = NewTempParent();
        string planted = Path.Combine(_packages.Scratch, "planted");
        _ = Directory.CreateDirectory(planted);
        // A config that would move the global packages folder, and one that is not XML: either would change or refuse the run.
        string bogusFolder = Path.Combine(_packages.Scratch, "bogus-packages");
        await File.WriteAllTextAsync(Path.Combine(planted, "nuget.config"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <config>
                <add key="globalPackagesFolder" value="{bogusFolder}" />
              </config>
            </configuration>
            """, TestContext.Current.CancellationToken);

        TrustRoots expected;
        using (EnvironmentScope scope = new(("TMPDIR", clean), ("NUGET_PACKAGES", null)))
        {
            expected = await TrustRoots.ResolveAsync(repository, repository, runTempRoot: null, TestContext.Current.CancellationToken);
        }

        TrustRoots actual;
        using (EnvironmentScope scope = new(("TMPDIR", planted), ("NUGET_PACKAGES", null)))
        {
            actual = await TrustRoots.ResolveAsync(repository, repository, runTempRoot: null, TestContext.Current.CancellationToken);
        }

        Assert.True(actual.Valid);
        Assert.Equal(expected.PackagesRoot, actual.PackagesRoot, StringComparer.Ordinal);
        Assert.NotEqual(Path.GetFullPath(bogusFolder), Path.GetFullPath(actual.PackagesRoot), StringComparer.Ordinal);
        // The probe made nothing in the temp directory (NuGet's own lock scratch aside): its root is elsewhere.
        Assert.Empty(OwnEntries(clean));
        Assert.Equal(Path.Combine(planted, "nuget.config"), Assert.Single(OwnEntries(planted)), StringComparer.Ordinal);
    }

    [Fact]
    public async Task PackagesRootProbe_RunsFromItsOwnRootAndLeavesThePackagesRootAndTheRunUnchangedAsync()
    {
        string repository = _packages.Repo.Root;
        string parent = NewTempParent();

        TrustRoots roots;
        using (EnvironmentScope scope = new(("TMPDIR", parent), ("NUGET_PACKAGES", null)))
        {
            roots = await TrustRoots.ResolveAsync(repository, repository, runTempRoot: null, TestContext.Current.CancellationToken);
        }

        Assert.True(roots.Valid);
        Assert.True(Path.IsPathRooted(roots.PackagesRoot));
        // The packages root is the dotnet's own answer, the same one `dotnet nuget locals` gives from the repository.
        string[] lines = await TrustRoots.RunDotnetAsync(repository, "NUGET_PACKAGES", TrustRoots.ResolveTrustedDotnetPath(roots.NetCoreRoot),
            TestContext.Current.CancellationToken, "nuget", "locals", "global-packages", "--list");
        Assert.Contains(lines, l => l.Contains(roots.PackagesRoot.TrimEnd('/'), StringComparison.Ordinal));
        Assert.Empty(OwnEntries(parent));
    }

    // ---- a config / tool error is a gate error ----

    [Fact]
    public async Task VerifyThatRejectsTheConfigFileOption_IsAGateFailureAndNeverASignatureVerdictAsync()
    {
        (string folder, string dll) = await _packages.WriteSomePackageDllAsync();
        await RealPackages.WriteSignatureOnlyAsync(Path.Combine(folder, "some.package.1.0.0.nupkg"), [1, 2, 3]);
        // The CLI's parse error names the option; the verification is not asked again without it.
        string fake = FakeDotnets.Install(_packages.Scratch, "echo \"Unrecognized option '--configfile'\" >&2\nexit 1");

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(fake, dll);

        ToolProblem? problem = cache.GateProblem();
        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("--configfile", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SignatureInvalid, problem.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(cache.IsTrustedAnalyzer(dll));
        Assert.DoesNotContain(SignatureInvalid, SignedPackageRepo.ReasonOf(cache, dll), StringComparison.OrdinalIgnoreCase);
    }

    // The pipeline's own join (CheckPipeline.CollectFinalProblems, a private method, reached by reflection): a gate failure
    // reaches the report as the one SY-TRUST problem, the run exits 2, and no per-candidate verdict (SY-SUPPRESS) stands beside it.
    [Fact]
    public async Task GateFailure_FlowsThroughThePipelineToTheReportAsSyTrustWithExit2Async()
    {
        (string folder, string dll) = await _packages.WriteSomePackageDllAsync();
        await RealPackages.WriteSignatureOnlyAsync(Path.Combine(folder, "some.package.1.0.0.nupkg"), [1, 2, 3]);
        string fake = FakeDotnets.Install(_packages.Scratch, "echo 'Error reading the configuration file' >&2\nexit 1");
        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(fake, dll);
        TrackedFiles tracked = await TrackedFiles.LoadAsync(_packages.Repo.Root, TestContext.Current.CancellationToken);

        MethodInfo collect = typeof(CheckPipeline).GetMethod("CollectFinalProblems", BindingFlags.NonPublic | BindingFlags.Static)!;
        List<ToolProblem> problems = (List<ToolProblem>)collect.Invoke(null, [new List<ToolProblem>(), tracked, null, null, cache])!;
        CheckReport report = _packages.Repo.Build([.. problems]);

        Assert.Equal(2, report.ExitCode);
        ToolProblem trust = Assert.Single(report.Problems, p => p.Id is "SY-TRUST");
        Assert.Contains("Error reading the configuration file", trust.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Findings, f => f.RuleId is "SY-SUPPRESS");
        Assert.DoesNotContain(report.Problems, p => p.Message.Contains(SignatureInvalid, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task VerifyThatFailsWithoutASignatureAnswer_IsTheSyTrustToolProblemAndNeverSignatureInvalidAsync()
    {
        (string folder, string dll) = await _packages.WriteSomePackageDllAsync();
        // A nupkg with a signature entry, so verify actually runs (a package without one is refused before any process starts).
        await RealPackages.WriteSignatureOnlyAsync(Path.Combine(folder, "some.package.1.0.0.nupkg"), [1, 2, 3]);
        // The tool dies on a config it cannot read: no word about the package's signature.
        string fake = FakeDotnets.Install(_packages.Scratch, "echo 'Error reading the configuration file' >&2\nexit 1");

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(fake, dll);

        ToolProblem? problem = cache.GateProblem();
        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("Error reading the configuration file", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SignatureInvalid, problem.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(cache.IsTrustedAnalyzer(dll));
        Assert.DoesNotContain(SignatureInvalid, SignedPackageRepo.ReasonOf(cache, dll), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifyThatPrintsNuGetsWordsAboutTheSignature_IsTheVerdictAndNotAGateProblemAsync()
    {
        (string folder, string dll) = await _packages.WriteSomePackageDllAsync();
        await RealPackages.WriteSignatureOnlyAsync(Path.Combine(folder, "some.package.1.0.0.nupkg"), [1, 2, 3]);
        string fake = FakeDotnets.Install(_packages.Scratch, "echo 'The package is not signed.'\nexit 1");

        PackageSignatureTrust.Cache cache = await _packages.EvaluateAsync(fake, dll);

        Assert.Null(cache.GateProblem());
        Assert.Equal("(package some.package 1.0.0: signature invalid (The package is not signed.))", SignedPackageRepo.ReasonOf(cache, dll));
    }
}
