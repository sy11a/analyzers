using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The foreign-analyzer rule of <see cref="SuppressorAllowlist.GetRefusalReason"/>: an allowlisted suppressor is refused when the
/// project also loads an analyzer that no trust source vouches for, and the refusal names that analyzer.
/// </summary>
public sealed class SuppressorAllowlistForeignAnalyzerTests : IDisposable
{
    private const string Suppressor = "Sy11a.Analyzers.Suppressors.dll";
    private const string ForeignRelative = "other.package/1.0.0/analyzers/dotnet/cs/Foreign.dll";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-suppress-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Repository => Path.Combine(_root, "repo");

    private string PackagesRoot => Path.Combine(_root, "packages");

    private string NetCoreRoot => Path.Combine(_root, "dotnet");

    private static string OwnRelative(string dll) => $"Sy11a.Analyzers/{AuditedSdk.PackageVersion}/analyzers/dotnet/cs/{dll}";

    private static string Touch(string root, string relative)
    {
        string path = Path.Combine(root, relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    private TrustRoots Trust(string? packagesRoot = null) => new(packagesRoot ?? PackagesRoot, NetCoreRoot, "10.0.0", Repository);

    private static CompiledProject Project(params string[] analyzers) =>
        new("P", "net10.0", "p.sarif") { Analyzers = analyzers };

    private (SuppressorAllowlist.AllowlistResult Result, string? Foreign) Refusal(
        CompiledProject project, PackageSignatureTrust.Cache? signatureTrust = null, TrustRoots? trust = null, bool selfPolicy = false)
    {
        CheckState state = new(Repository, trust ?? Trust(), selfPolicy, TrackedFiles.Unavailable, signatureTrust);
        SuppressorAllowlist.AllowlistResult result = SuppressorAllowlist.GetRefusalReason(state, project, "SYS0001", "CA1515", out string? foreign);
        return (result, foreign);
    }

    private string TrustedSuppressor() => Touch(PackagesRoot, OwnRelative(Suppressor));

    [Fact]
    public void ASuppressorAloneIsAllowed() =>
        Assert.Equal((SuppressorAllowlist.AllowlistResult.Allowed, null), Refusal(Project(TrustedSuppressor())));

    [Fact]
    public void AnAnalyzerUnderTheDotnetRootIsAllowedNextToTheSuppressor()
    {
        string runtimeDll = Touch(NetCoreRoot, "sdk/10.0.0/Analyzers/Microsoft.CodeAnalysis.NetAnalyzers.dll");

        Assert.Equal((SuppressorAllowlist.AllowlistResult.Allowed, null), Refusal(Project(TrustedSuppressor(), runtimeDll)));
    }

    [Theory]
    [InlineData("Sy11a.Analyzers.TestGate.dll")]
    [InlineData("Sy11a.Analyzers.Policy.dll")]
    [InlineData("Sy11a.Analyzers.Architecture.dll")]
    [InlineData("Sy11a.Metrics.dll")]
    [InlineData("YamlDotNet.dll")]
    public void APackageOwnDllIsAllowedNextToTheSuppressor(string dll)
    {
        string own = Touch(PackagesRoot, OwnRelative(dll));

        Assert.Equal((SuppressorAllowlist.AllowlistResult.Allowed, null), Refusal(Project(TrustedSuppressor(), own)));
    }

    [Fact]
    public void AForeignAnalyzerWithoutSignatureVerdictsIsRefusedAndNamedByItsPackagePath()
    {
        string foreign = Touch(PackagesRoot, ForeignRelative);

        Assert.Equal((SuppressorAllowlist.AllowlistResult.ProjectLoadsUntrustedAnalyzer, $"</{ForeignRelative}>"),
            Refusal(Project(TrustedSuppressor(), foreign)));
    }

    [Fact]
    public void AForeignAnalyzerTheSignatureVerdictsTrustIsAllowed()
    {
        string foreign = Touch(PackagesRoot, ForeignRelative);
        PackageSignatureTrust.Cache cache = new(Trust());
        cache.Record(new PackageSignatureTrust.Candidate("other.package", "1.0.0", foreign, "analyzers/dotnet/cs/Foreign.dll"), reason: null);

        Assert.Equal((SuppressorAllowlist.AllowlistResult.Allowed, null), Refusal(Project(TrustedSuppressor(), foreign), cache));
    }

    [Fact]
    public void AForeignAnalyzerTheSignatureVerdictsRefuseIsNamedWithThePackageAndTheReason()
    {
        string foreign = Touch(PackagesRoot, ForeignRelative);
        PackageSignatureTrust.Cache cache = new(Trust());
        cache.Record(new PackageSignatureTrust.Candidate("other.package", "1.0.0", foreign, "analyzers/dotnet/cs/Foreign.dll"), "no author signature");

        Assert.Equal((SuppressorAllowlist.AllowlistResult.ProjectLoadsUntrustedAnalyzer, $"</{ForeignRelative} (package other.package 1.0.0: no author signature)>"),
            Refusal(Project(TrustedSuppressor(), foreign), cache));
    }

    [Fact]
    public void AForeignAnalyzerTheSignatureVerdictsNeverSawIsNamedByItsPackagePath()
    {
        string foreign = Touch(PackagesRoot, ForeignRelative);
        PackageSignatureTrust.Cache cache = new(Trust());

        Assert.Equal((SuppressorAllowlist.AllowlistResult.ProjectLoadsUntrustedAnalyzer, $"</{ForeignRelative}>"),
            Refusal(Project(TrustedSuppressor(), foreign), cache));
    }

    [Fact]
    public void AForeignAnalyzerOutsideThePackagesRootIsNamedByItsFullPath()
    {
        string foreign = Touch(_root, "elsewhere/Foreign.dll");

        Assert.Equal((SuppressorAllowlist.AllowlistResult.ProjectLoadsUntrustedAnalyzer, $"<{foreign}>"),
            Refusal(Project(TrustedSuppressor(), foreign)));
    }

    [Fact]
    public void ADotDotSpelledAnalyzerIsRefusedWithItsRawSpellingAndTheReason()
    {
        string spelled = Path.Combine(PackagesRoot, "other.package", "..", "other.package", "Foreign.dll");

        (SuppressorAllowlist.AllowlistResult result, string? foreign) = Refusal(Project(TrustedSuppressor(), spelled));

        Assert.Equal(SuppressorAllowlist.AllowlistResult.ProjectLoadsUntrustedAnalyzer, result);
        Assert.StartsWith($"<{spelled}> (", foreign, StringComparison.Ordinal);
        Assert.EndsWith(")", foreign, StringComparison.Ordinal);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void OnUnixABackslashSpelledAnalyzerIsRefusedWithItsRawSpellingAndTheReason()
    {
        string spelled = Path.Combine(PackagesRoot, "other.package\\1.0.0\\Foreign.dll");

        (SuppressorAllowlist.AllowlistResult result, string? foreign) = Refusal(Project(TrustedSuppressor(), spelled));

        Assert.Equal(SuppressorAllowlist.AllowlistResult.ProjectLoadsUntrustedAnalyzer, result);
        Assert.StartsWith($"<{spelled.Replace("\\", "\\\\", StringComparison.Ordinal)}> (", foreign, StringComparison.Ordinal);
    }

    [Fact]
    public void AForeignAnalyzerThroughALinkCycleIsNamedByItsNormalizedPathWithOrWithoutSignatureVerdicts()
    {
        string cyclic = LinkCycle.In(_root);
        string foreign = Path.Combine(cyclic, "Foreign.dll");
        CompiledProject project = Project(TrustedSuppressor(), foreign);

        Assert.Equal((SuppressorAllowlist.AllowlistResult.ProjectLoadsUntrustedAnalyzer, $"<{foreign}>"), Refusal(project));
        Assert.Equal((SuppressorAllowlist.AllowlistResult.ProjectLoadsUntrustedAnalyzer, $"<{foreign}>"), Refusal(project, new PackageSignatureTrust.Cache(Trust())));
    }

    // The in-tree suppressor (--self-policy) is the trusted source while the packages root itself cannot be resolved.
    [Fact]
    public void AForeignAnalyzerWhenThePackagesRootCannotBeResolvedIsNamedByItsNormalizedPath()
    {
        string cyclicRoot = Path.Combine(LinkCycle.In(_root), "packages");
        string inTree = Touch(Repository, $"src/Sy11a.Analyzers.Suppressors/bin/Debug/net10.0/{Suppressor}");
        string foreign = Touch(_root, "elsewhere/Foreign.dll");

        Assert.Equal((SuppressorAllowlist.AllowlistResult.ProjectLoadsUntrustedAnalyzer, $"<{foreign}>"),
            Refusal(Project(inTree, foreign), trust: Trust(cyclicRoot), selfPolicy: true));
    }

    [Fact]
    public void TheInTreeSuppressorUnderSelfPolicyIsAllowedAlone()
    {
        string inTree = Touch(Repository, $"src/Sy11a.Analyzers.Suppressors/bin/Debug/net10.0/{Suppressor}");

        Assert.Equal((SuppressorAllowlist.AllowlistResult.Allowed, null), Refusal(Project(inTree), selfPolicy: true));
    }

    // An untrusted analyzer wins over a no-verdict one wherever it stands (#1221): an untrusted one followed by a no-verdict one
    // stays untrusted.
    [Fact]
    public void AnUntrustedAnalyzerBeforeANoVerdictOneKeepsTheUntrustedKindAndIsTheOnlyOneNamed()
    {
        string untrusted = Touch(PackagesRoot, "aaa.package/1.0.0/analyzers/dotnet/cs/Untrusted.dll");
        string noVerdict = Touch(PackagesRoot, "zzz.package/1.0.0/analyzers/dotnet/cs/NoVerdict.dll");
        PackageSignatureTrust.Cache cache = new(Trust());
        cache.RecordNoVerdict(
            new PackageSignatureTrust.Candidate("zzz.package", "1.0.0", PathHelper.ResolveFinal(noVerdict)!, "analyzers/dotnet/cs/NoVerdict.dll"),
            "the signature verification could not run");

        Assert.Equal(
            (SuppressorAllowlist.AllowlistResult.ProjectLoadsUntrustedAnalyzer, "</aaa.package/1.0.0/analyzers/dotnet/cs/Untrusted.dll>"),
            Refusal(Project(TrustedSuppressor(), untrusted, noVerdict), cache));
    }

    // #1221: the walk does not stop at a no-verdict analyzer: an untrusted one after it decides the kind and is named.
    [Fact]
    public void ANoVerdictAnalyzerBeforeAnUntrustedOneGivesTheUntrustedKindAndNamesTheUntrustedPath()
    {
        string noVerdict = Touch(PackagesRoot, "aaa.package/1.0.0/analyzers/dotnet/cs/NoVerdict.dll");
        string untrusted = Touch(PackagesRoot, "zzz.package/1.0.0/analyzers/dotnet/cs/Untrusted.dll");
        PackageSignatureTrust.Cache cache = new(Trust());
        cache.RecordNoVerdict(
            new PackageSignatureTrust.Candidate("aaa.package", "1.0.0", PathHelper.ResolveFinal(noVerdict)!, "analyzers/dotnet/cs/NoVerdict.dll"),
            "the signature verification could not run");

        Assert.Equal(
            (SuppressorAllowlist.AllowlistResult.ProjectLoadsUntrustedAnalyzer, "</zzz.package/1.0.0/analyzers/dotnet/cs/Untrusted.dll>"),
            Refusal(Project(TrustedSuppressor(), noVerdict, untrusted), cache));
    }

    // #1221: a no-verdict analyzer alone (no untrusted one anywhere) stays "not judged".
    [Fact]
    public void ANoVerdictAnalyzerAloneGivesTheNoVerdictKindAndNamesNothing()
    {
        string noVerdict = Touch(PackagesRoot, "aaa.package/1.0.0/analyzers/dotnet/cs/NoVerdict.dll");
        PackageSignatureTrust.Cache cache = new(Trust());
        cache.RecordNoVerdict(
            new PackageSignatureTrust.Candidate("aaa.package", "1.0.0", PathHelper.ResolveFinal(noVerdict)!, "analyzers/dotnet/cs/NoVerdict.dll"),
            "the signature verification could not run");

        Assert.Equal((SuppressorAllowlist.AllowlistResult.NoVerdict, null), Refusal(Project(TrustedSuppressor(), noVerdict), cache));
    }
}
