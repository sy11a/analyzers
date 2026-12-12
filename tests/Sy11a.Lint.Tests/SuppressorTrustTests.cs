using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// Which DiagnosticSuppressors may silence a gated rule: only with their own package's analyzer, loaded from the
/// exact trusted path, and with no untrusted analyzer next to it that could declare the same id.
/// </summary>
public sealed class SuppressorTrustTests : IDisposable
{
    private const string NotThePinnedMeziantouVersion = "3.0.316";
    private const string NotThePinnedVersion = "1.0.0";

    private readonly TestRepo _repo = new()
    {
        Catalog = TestRepo.CatalogOf(TestRepo.SuppressibleRules),
    };

    private InjectLayout? _profile;

    public void Dispose()
    {
        _repo.Dispose();
        _profile?.Dispose();
    }

    private string Meziantou(string version, string band, string language, string dll) =>
        Path.Combine(_repo.PackagesRoot, "meziantou.analyzer", version, "analyzers", "dotnet", band, language, dll);

    // The one path the MAS suppressors trust: the pinned version's analyzer dll for roslyn 4.7.
    private string TrustedMeziantou => Meziantou(PackageLocation.MeziantouAnalyzerVersion, "roslyn4.7", "cs", "Meziantou.Analyzer.dll");

    // The reason text SY-SUPPRESS appends when the exemption of an allowlisted suppressor is refused (M4 fix 21).
    private const string SourceNotTrusted = "; exemption refused: the suppressor's own source is not trusted";

    private static string UntrustedAnalyzer(string path) => $"; exemption refused: the project loads an untrusted analyzer <{path}>";

    // A path under the packages root is named relative to it ("/id/version/...").
    private static string UntrustedPackageAnalyzer(string suppression, string relativeToPackagesRoot) =>
        suppression + UntrustedAnalyzer("/" + relativeToPackagesRoot.TrimStart('/'));

    private static string Base(string ruleId, string suppressor) => $"{ruleId} is suppressed by DiagnosticSuppressor {suppressor}";

    // The message of the one SY-SUPPRESS finding for the suppression, or null when the suppression was accepted.
    private string? RefusalMessage(string ruleId, string suppressor, Func<TestRepo, IReadOnlyList<string>> analyzers)
    {
        _repo.AddSuppressed(ruleId, analyzers(_repo), DiagSuppression.Suppressor(suppressor));
        return _repo.BuildSuppressRefusal();
    }

    // The only analyzer is the wrong one, so the refusal is "the suppressor's own source is not trusted".
    private void AssertMas0003SourceNotTrusted(Func<TestRepo, IReadOnlyList<string>> analyzers)
        => Assert.Equal(Base("IDE0058", "MAS0003") + SourceNotTrusted, RefusalMessage("IDE0058", "MAS0003", analyzers));

    // True when the report holds the SY-SUPPRESS finding for the suppression, false when the suppression was accepted.
    private bool IsSuppressedFinding(string ruleId, string suppressor, Func<TestRepo, IReadOnlyList<string>> analyzers) =>
        RefusalMessage(ruleId, suppressor, analyzers) is not null;

    // #867: the pinned path spelled with a `..` segment is not the pinned path.
    [Fact]
    public void Mas0003_WithAnAnalyzerPathSpelledWithDotDot_IsRefused()
    {
        string spelled = Path.Combine(_repo.PackagesRoot, "meziantou.analyzer", PackageLocation.MeziantouAnalyzerVersion, "analyzers", "dotnet", "roslyn4.7", "..", "roslyn4.7", "cs", "Meziantou.Analyzer.dll");

        string? message = RefusalMessage("IDE0058", "MAS0003", _ => [spelled]);

        Assert.NotNull(message);
        Assert.StartsWith(Base("IDE0058", "MAS0003") + SourceNotTrusted, message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PackageLocation.MeziantouAnalyzerVersion, "roslyn4.7", "cs", "Meziantou.Analyzer.dll", false)]
    [InlineData(PackageLocation.MeziantouAnalyzerVersion, "roslyn4.14", "cs", "Meziantou.Analyzer.dll", false)]
    [InlineData(PackageLocation.MeziantouAnalyzerVersion, "ROSLYN4.7", "cs", "Meziantou.Analyzer.dll", false)]
    [InlineData(NotThePinnedMeziantouVersion, "roslyn4.7", "cs", "Meziantou.Analyzer.dll", true)]
    [InlineData(PackageLocation.MeziantouAnalyzerVersion, "roslyn", "cs", "Meziantou.Analyzer.dll", true)]
    [InlineData(PackageLocation.MeziantouAnalyzerVersion, "net8.0", "cs", "Meziantou.Analyzer.dll", true)]
    [InlineData(PackageLocation.MeziantouAnalyzerVersion, "roslyn4.7", "vb", "Meziantou.Analyzer.dll", true)]
    [InlineData(PackageLocation.MeziantouAnalyzerVersion, "roslyn4.7", "cs", "Meziantou.Analyzer.CodeFixers.dll", true)]
    [InlineData(PackageLocation.MeziantouAnalyzerVersion, "roslyn4.7", "cs", "Other.dll", true)]
    public void Mas0003_PassesOnlyWithMeziantouAnalyzerDllAtThePinnedPath(string version, string band, string language, string dll, bool finding)
    {
        string? message = RefusalMessage("IDE0058", "MAS0003", _ => [Meziantou(version, band, language, dll)]);

        // The only analyzer is the wrong one, so the refusal is "the suppressor's own source is not trusted".
        Assert.Equal(finding ? Base("IDE0058", "MAS0003") + SourceNotTrusted : null, message);
    }

    // The pinned version folder is a link to itself: the dll is spelled at exactly the trusted path, and the path cannot be resolved.
    [Fact]
    public void Mas0003_WithTheDllAtThePinnedPathBehindALinkCycle_IsRefusedBecauseTheSourceIsNotTrusted()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        string versionFolder = Path.Combine(_repo.PackagesRoot, "meziantou.analyzer", PackageLocation.MeziantouAnalyzerVersion);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(versionFolder)!);
        _ = Directory.CreateSymbolicLink(versionFolder, versionFolder);

        AssertMas0003SourceNotTrusted(_ => [TrustedMeziantou]);
    }

    [Fact]
    public void Mas0003_WithTheDllOneFolderDeeper_IsRefusedBecauseTheSourceIsNotTrusted()
        => AssertMas0003SourceNotTrusted(r => [Path.Combine(r.PackagesRoot, "meziantou.analyzer", PackageLocation.MeziantouAnalyzerVersion, "analyzers", "dotnet", "roslyn4.7", "cs", "sub", "Meziantou.Analyzer.dll")]);

    [Fact]
    public void Mas0003_WithTheDllInTheRepository_IsRefusedBecauseTheSourceIsNotTrusted()
        => AssertMas0003SourceNotTrusted(r => [r.FullPath("tools/Meziantou.Analyzer.dll")]);

    [Fact]
    public void ARepositoryAnalyzerNextToTheTrustedOne_RefusesTheExemptionNamingItsFullPath()
    {
        string? message = RefusalMessage(
            "IDE0058",
            "MAS0003",
            r => [TrustedMeziantou, r.FullPath("tools/Evil.dll")]);

        Assert.Equal(Base("IDE0058", "MAS0003") + UntrustedAnalyzer(_repo.FullPath("tools/Evil.dll")), message);
    }

    private const string BackslashReason = "contains '\\', which is not a path separator on this platform";
    private const string SegmentReason = "contains a '.' or '..' segment";

    // #841: the untrusted analyzer is named with the spelling that made it untrusted.
    [Theory]
    [InlineData("tools/../Evil.dll", SegmentReason, false)]
    [InlineData("tools\\Evil.dll", BackslashReason, true)]
    public void AnAnalyzerWithAnUntrustedSpellingNextToTheTrustedOne_RefusesTheExemptionNamingThePathAndTheReason(string tail, string reason, bool unixOnly)
    {
        Assert.SkipWhen(unixOnly && OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        string spelled = _repo.Root + "/" + tail;
        string? message = RefusalMessage(
            "IDE0058",
            "MAS0003",
            _ => [TrustedMeziantou, spelled]);

        Assert.Equal(Base("IDE0058", "MAS0003") + UntrustedAnalyzer(spelled.Replace("\\", "\\\\", StringComparison.Ordinal)) + $" ({reason})", message);
    }

    [Theory]
    [InlineData("tools/../Meziantou.Analyzer.dll", SegmentReason, false)]
    [InlineData("tools\\Meziantou.Analyzer.dll", BackslashReason, true)]
    public void TheSuppressorsOwnDllWithAnUntrustedSpelling_IsRefusedNamingThePathAndTheReason(string tail, string reason, bool unixOnly)
    {
        Assert.SkipWhen(unixOnly && OperatingSystem.IsWindows(), "a backslash is a separator on Windows");

        string spelled = _repo.Root + "/" + tail;
        string? message = RefusalMessage("IDE0058", "MAS0003", _ => [spelled]);

        Assert.Equal(Base("IDE0058", "MAS0003") + SourceNotTrusted + $"; {spelled.Replace("\\", "\\\\", StringComparison.Ordinal)} {reason}", message);
    }

    [Fact]
    public void AnUntrustedPackageAnalyzerNextToTheTrustedOne_RefusesTheExemptionNamingItRelativeToThePackagesRoot()
    {
        string? message = RefusalMessage(
            "IDE0058",
            "MAS0003",
            r => [TrustedMeziantou, Path.Combine(r.PackagesRoot, "evil.package", NotThePinnedVersion, "analyzers", "dotnet", "cs", "Evil.dll")]);

        Assert.Equal(UntrustedPackageAnalyzer(Base("IDE0058", "MAS0003"), "evil.package/1.0.0/analyzers/dotnet/cs/Evil.dll"), message);
    }

    [Fact]
    public void AnEmptyAnalyzerList_IsNotExemptAndKeepsThePlainMessage() =>
        Assert.Equal(Base("IDE0058", "MAS0003"), RefusalMessage("IDE0058", "MAS0003", _ => []));

    [Fact]
    public void AnAllowlistedSuppressorBoundToAnotherRule_IsRefusedWithThePlainMessage() =>
        Assert.Equal(Base("CA1822", "MAS0003"), RefusalMessage("CA1822", "MAS0003", r => r.HealthyAnalyzers()));

    [Fact]
    public void AnUnknownSuppressor_IsRefusedWithThePlainMessage() =>
        Assert.Equal(Base("IDE0058", "EVIL0001"), RefusalMessage("IDE0058", "EVIL0001", r => r.HealthyAnalyzers()));

    [Theory]
    [MemberData(nameof(SuppressorPairs.Allowlisted), MemberType = typeof(SuppressorPairs))]
    public void TheHealthyRecord_ExemptsEveryAllowlistedPair(string suppressor, string ruleId) =>
        Assert.False(IsSuppressedFinding(ruleId, suppressor, r => r.HealthyAnalyzers()));

    [Theory]
    // 2.0.0 and 2.1.0 left the trusted set on 2026-11-20 (#1280): their exact layout must stay refused.
    [InlineData("xunit.analyzers/2.0.0/analyzers/dotnet/cs/xunit.analyzers.dll", true)]
    [InlineData("xunit.analyzers/2.0.0/analyzers/dotnet/cs/xunit.analyzers.fixes.dll", true)]
    [InlineData("xunit.analyzers/2.1.0/analyzers/dotnet/cs/xunit.analyzers.dll", true)]
    [InlineData("xunit.analyzers/2.1.0/analyzers/dotnet/cs/xunit.analyzers.fixes.dll", true)]
    [InlineData("xunit.analyzers/2.2.0/analyzers/dotnet/cs/xunit.analyzers.dll", false)]
    [InlineData("xunit.analyzers/2.2.0/analyzers/dotnet/cs/xunit.analyzers.fixes.dll", false)]
    [InlineData("xunit.analyzers/2.3.0/analyzers/dotnet/cs/xunit.analyzers.dll", false)]
    [InlineData("xunit.analyzers/2.3.0/analyzers/dotnet/cs/xunit.analyzers.fixes.dll", false)]
    [InlineData("xunit.analyzers/2.3.1/analyzers/dotnet/cs/xunit.analyzers.dll", true)]
    [InlineData("xunit.analyzers/2.4.1/analyzers/dotnet/cs/xunit.analyzers.dll", true)]
    [InlineData("xunit.analyzers/1.20.0/analyzers/dotnet/cs/xunit.analyzers.dll", true)]
    [InlineData("xunit.analyzers/1.0.0-pre.3/analyzers/dotnet/cs/xunit.analyzers.fixes.dll", true)]
    [InlineData("xunit.analyzers/2.2.0/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("xunit.analyzers/2.2.0/analyzers/dotnet/vb/xunit.analyzers.dll", true)]
    [InlineData("xunit.analyzers/2.3.0/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("xunit.analyzers/2.3.0/analyzers/dotnet/vb/xunit.analyzers.dll", true)]
    [InlineData("xunit.analyzers/2.3.0/analyzers/dotnet/cs/sub/xunit.analyzers.dll", true)]
    [InlineData("xunit.analyzers/latest/analyzers/dotnet/cs/xunit.analyzers.dll", true)]
    public void XunitSuppressor_NeedsAnExactPinnedVersionAndTheExactLayout(string relative, bool finding)
    {
        string? message = RefusalMessage("CA1515", "xUnitSuppress-CA1515", r => [Path.Combine(r.PackagesRoot, relative)]);

        Assert.Equal(finding ? Base("CA1515", "xUnitSuppress-CA1515") + SourceNotTrusted : null, message);
    }

    [Theory]
    [InlineData("microsoft.codeanalysis.analyzers/3.3.4/analyzers/dotnet/cs/Microsoft.CodeAnalysis.Analyzers.dll", false)]
    [InlineData("microsoft.codeanalysis.analyzers/3.3.4/analyzers/dotnet/vb/Microsoft.CodeAnalysis.CSharp.Analyzers.dll", false)]
    [InlineData("microsoft.codeanalysis.analyzers/3.11.0/analyzers/dotnet/cs/Microsoft.CodeAnalysis.Analyzers.dll", false)]
    [InlineData("humanizer.core/3.0.10/analyzers/dotnet/roslyn4.7/cs/Humanizer.Analyzers.dll", false)]
    [InlineData("modelcontextprotocol.core/2.1.0/analyzers/dotnet/cs/ModelContextProtocol.Analyzers.dll", false)]
    [InlineData("modelcontextprotocol.core/2.1.1/analyzers/dotnet/cs/ModelContextProtocol.Analyzers.dll", true)]
    [InlineData("modelcontextprotocol.core/2.0.0/analyzers/dotnet/cs/ModelContextProtocol.Analyzers.dll", true)]
    [InlineData("modelcontextprotocol.core/2.1.0/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("modelcontextprotocol.core/2.1.0/analyzers/dotnet/cs/sub/ModelContextProtocol.Analyzers.dll", true)]
    [InlineData("modelcontextprotocol.core/2.1.0/analyzers/cs/ModelContextProtocol.Analyzers.dll", true)]
    [InlineData("modelcontextprotocol.core/2.1.0/analyzers/dotnet/roslyn4.7/cs/ModelContextProtocol.Analyzers.dll", true)]
    [InlineData("modelcontextprotocol.core/2.1.0/analyzers/dotnet/cs/ModelContextProtocol.Analyzers.resources.dll", true)]
    [InlineData("modelcontextprotocol.core/2.1.0/analyzers/dotnet/vb/ModelContextProtocol.Analyzers.dll", true)]
    [InlineData("modelcontextprotocol.core/2.4.1/analyzers/dotnet/cs/ModelContextProtocol.Analyzers.dll", false)]
    [InlineData("modelcontextprotocol.core/2.4.2/analyzers/dotnet/cs/ModelContextProtocol.Analyzers.dll", true)]
    [InlineData("modelcontextprotocol.core/2.4.0/analyzers/dotnet/cs/ModelContextProtocol.Analyzers.dll", true)]
    [InlineData("modelcontextprotocol.core/2.4.1/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("modelcontextprotocol.core/2.4.1/analyzers/dotnet/cs/sub/ModelContextProtocol.Analyzers.dll", true)]
    [InlineData("modelcontextprotocol.core/2.4.1/analyzers/cs/ModelContextProtocol.Analyzers.dll", true)]
    [InlineData("modelcontextprotocol.core/2.4.1/analyzers/dotnet/roslyn4.7/cs/ModelContextProtocol.Analyzers.dll", true)]
    [InlineData("modelcontextprotocol.core/2.4.1/analyzers/dotnet/cs/ModelContextProtocol.Analyzers.resources.dll", true)]
    [InlineData("modelcontextprotocol.core/2.4.1/analyzers/dotnet/vb/ModelContextProtocol.Analyzers.dll", true)]
    [InlineData("microsoft.net.illink.tasks/8.0.26/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", false)]
    [InlineData("microsoft.net.illink.tasks/8.0.26/analyzers/dotnet/cs/ILLink.CodeFixProvider.dll", false)]
    [InlineData("microsoft.net.illink.tasks/8.0.25/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/8.0.26/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("microsoft.net.illink.tasks/8.0.26/analyzers/dotnet/cs/sub/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/8.0.26/analyzers/dotnet/vb/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/8.0.26/analyzers/cs/ILLink.RoslynAnalyzer.dll", true)]
    // 10.0.6 left the trusted set on 2026-11-20 (#1328): its exact layout must stay refused.
    [InlineData("microsoft.net.illink.tasks/10.0.6/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.6/analyzers/dotnet/cs/ILLink.CodeFixProvider.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.5/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.6/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.6/analyzers/dotnet/cs/sub/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.6/analyzers/dotnet/vb/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.6/analyzers/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.12/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", false)]
    [InlineData("microsoft.net.illink.tasks/10.0.12/analyzers/dotnet/cs/ILLink.CodeFixProvider.dll", false)]
    [InlineData("microsoft.net.illink.tasks/10.0.11/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.12/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.12/analyzers/dotnet/cs/sub/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.12/analyzers/dotnet/vb/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.12/analyzers/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.13/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", false)]
    [InlineData("microsoft.net.illink.tasks/10.0.13/analyzers/dotnet/cs/ILLink.CodeFixProvider.dll", false)]
    [InlineData("microsoft.net.illink.tasks/10.0.14/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.13/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.13/analyzers/dotnet/cs/sub/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.13/analyzers/dotnet/vb/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.13/analyzers/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/8.0.34/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", false)]
    [InlineData("microsoft.net.illink.tasks/8.0.34/analyzers/dotnet/cs/ILLink.CodeFixProvider.dll", false)]
    [InlineData("microsoft.net.illink.tasks/8.0.33/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/8.0.35/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/8.0.34/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("microsoft.net.illink.tasks/8.0.34/analyzers/dotnet/cs/sub/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/8.0.34/analyzers/dotnet/vb/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/8.0.34/analyzers/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.15/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", false)]
    [InlineData("microsoft.net.illink.tasks/10.0.15/analyzers/dotnet/cs/ILLink.CodeFixProvider.dll", false)]
    [InlineData("microsoft.net.illink.tasks/10.0.16/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.15/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.15/analyzers/dotnet/cs/sub/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.15/analyzers/dotnet/vb/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/10.0.15/analyzers/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/11.0.0/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", false)]
    [InlineData("microsoft.net.illink.tasks/11.0.0/analyzers/dotnet/cs/ILLink.CodeFixProvider.dll", false)]
    [InlineData("microsoft.net.illink.tasks/11.0.1/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/11.0.0-rc.2/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/11.0.0/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("microsoft.net.illink.tasks/11.0.0/analyzers/dotnet/cs/sub/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/11.0.0/analyzers/dotnet/vb/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("microsoft.net.illink.tasks/11.0.0/analyzers/cs/ILLink.RoslynAnalyzer.dll", true)]
    [InlineData("awssdk.s3/4.0.25.3/analyzers/dotnet/cs/AWSSDK.S3.CodeAnalysis.dll", false)]
    [InlineData("awssdk.s3/4.0.25.3/analyzers/dotnet/cs/SharedAnalysisCode.dll", false)]
    [InlineData("awssdk.s3/4.0.25.2/analyzers/dotnet/cs/AWSSDK.S3.CodeAnalysis.dll", true)]
    [InlineData("awssdk.s3/4.0.25.3/analyzers/dotnet/cs/AWSSDK.BedrockRuntime.CodeAnalysis.dll", true)]
    [InlineData("awssdk.s3/4.0.25.3/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("awssdk.s3/4.0.25.3/analyzers/dotnet/cs/sub/AWSSDK.S3.CodeAnalysis.dll", true)]
    [InlineData("awssdk.s3/4.0.25.3/analyzers/dotnet/vb/AWSSDK.S3.CodeAnalysis.dll", true)]
    [InlineData("awssdk.s3/4.0.25.3/analyzers/cs/AWSSDK.S3.CodeAnalysis.dll", true)]
    [InlineData("awssdk.bedrockruntime/4.0.100.5/analyzers/dotnet/cs/AWSSDK.BedrockRuntime.CodeAnalysis.dll", false)]
    [InlineData("awssdk.bedrockruntime/4.0.100.5/analyzers/dotnet/cs/SharedAnalysisCode.dll", false)]
    [InlineData("awssdk.bedrockruntime/4.0.100.6/analyzers/dotnet/cs/AWSSDK.BedrockRuntime.CodeAnalysis.dll", true)]
    [InlineData("awssdk.bedrockruntime/4.0.100.5/analyzers/dotnet/cs/AWSSDK.S3.CodeAnalysis.dll", true)]
    [InlineData("awssdk.bedrockruntime/4.0.100.5/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("awssdk.bedrockruntime/4.0.100.5/analyzers/dotnet/cs/sub/AWSSDK.BedrockRuntime.CodeAnalysis.dll", true)]
    [InlineData("awssdk.bedrockruntime/4.0.100.5/analyzers/dotnet/vb/AWSSDK.BedrockRuntime.CodeAnalysis.dll", true)]
    [InlineData("awssdk.bedrockruntime/4.0.100.5/analyzers/cs/AWSSDK.BedrockRuntime.CodeAnalysis.dll", true)]
    [InlineData("opencvsharp4/4.13.0.20260627/analyzers/dotnet/cs/OpenCvSharp.Analyzers.dll", false)]
    [InlineData("opencvsharp4/4.13.0.20260626/analyzers/dotnet/cs/OpenCvSharp.Analyzers.dll", true)]
    [InlineData("opencvsharp4/4.13.0.20260627/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("opencvsharp4/4.13.0.20260627/analyzers/dotnet/cs/sub/OpenCvSharp.Analyzers.dll", true)]
    [InlineData("opencvsharp4/4.13.0.20260627/analyzers/dotnet/vb/OpenCvSharp.Analyzers.dll", true)]
    [InlineData("opencvsharp4/4.13.0.20260627/analyzers/cs/OpenCvSharp.Analyzers.dll", true)]
    [InlineData("xunit.analyzers/2.2.0/analyzers/dotnet/cs/xunit.analyzers.dll", false)]
    [InlineData("xunit.analyzers/2.2.0/analyzers/dotnet/cs/xunit.analyzers.fixes.dll", false)]
    [InlineData("xunit.analyzers/2.3.0/analyzers/dotnet/cs/xunit.analyzers.dll", false)]
    [InlineData("xunit.analyzers/2.3.0/analyzers/dotnet/cs/xunit.analyzers.fixes.dll", false)]
    // 2.0.0 and 2.1.0 left the trusted set on 2026-11-20 (#1280): their exact layout must stay refused.
    [InlineData("xunit.analyzers/2.0.0/analyzers/dotnet/cs/xunit.analyzers.dll", true)]
    [InlineData("xunit.analyzers/2.0.0/analyzers/dotnet/cs/xunit.analyzers.fixes.dll", true)]
    [InlineData("xunit.analyzers/2.1.0/analyzers/dotnet/cs/xunit.analyzers.dll", true)]
    [InlineData("xunit.analyzers/2.1.0/analyzers/dotnet/cs/xunit.analyzers.fixes.dll", true)]
    [InlineData("microsoft.codeanalysis.analyzers/3.3.5/analyzers/dotnet/cs/Microsoft.CodeAnalysis.Analyzers.dll", true)]
    [InlineData("microsoft.codeanalysis.analyzers/3.3.4/analyzers/dotnet/cs/Other.dll", true)]
    [InlineData("microsoft.codeanalysis.analyzers/3.3.4/analyzers/dotnet/cs/sub/Microsoft.CodeAnalysis.Analyzers.dll", true)]
    [InlineData("microsoft.codeanalysis.analyzers/3.3.4/analyzers/cs/Microsoft.CodeAnalysis.Analyzers.dll", true)]
    [InlineData("humanizer.core/3.0.9/analyzers/dotnet/roslyn4.7/cs/Humanizer.Analyzers.dll", true)]
    [InlineData("humanizer.core/3.0.10/analyzers/dotnet/cs/Humanizer.Analyzers.dll", true)]
    [InlineData("humanizer.core/3.0.10/analyzers/dotnet/roslyn4.7/cs/Other.dll", true)]
    public void PinnedTransitiveAnalyzers_AcceptOnlyTheirExactVersionAndSubPath(string relative, bool refused)
    {
        string? message = RefusalMessage("CA1822", "MAS0001", r => [.. r.HealthyAnalyzers(), Path.Combine(r.PackagesRoot, relative)]);

        // The healthy record holds MAS0001's own source; a refused extra analyzer is the untrusted one named.
        if (refused)
        {
            Assert.Equal(UntrustedPackageAnalyzer(Base("CA1822", "MAS0001"), relative), message);
        }
        else
        {
            Assert.Null(message);
        }
    }

    public static TheoryData<bool, string, bool, bool> InTreeSuppressorCases()
    {
        return new()
        {
            { true, "src/Sy11a.Analyzers.Suppressors/bin/Debug/netstandard2.0/Sy11a.Analyzers.Suppressors.dll", false, false },
            { true, "src/Sy11a.Analyzers.Suppressors/obj/Debug/netstandard2.0/Sy11a.Analyzers.Suppressors.dll", false, false },
            { false, "src/Sy11a.Analyzers.Suppressors/bin/Debug/netstandard2.0/Sy11a.Analyzers.Suppressors.dll", false, true },
            { true, "src/Sy11a.Analyzers.Suppressors/bin/Debug/netstandard2.0/Sy11a.Analyzers.Suppressors.dll", true, true },
            { true, "src/Sy11a.Analyzers.Suppressors/bin/Debug/netstandard2.0/Other.dll", false, true },
            { true, "src/Sy11a.Analyzers.Suppressors/Sy11a.Analyzers.Suppressors.dll", false, true },
            { true, "src/Sy11a.Analyzers.Suppressors/bin/Sy11a.Analyzers.Suppressors.dll", false, true },
            { true, "src/Other/bin/Debug/netstandard2.0/Sy11a.Analyzers.Suppressors.dll", false, true },
        };
    }

    [Theory]
    [MemberData(nameof(InTreeSuppressorCases))]
    public async Task Sys0001_FromTheInTreeSuppressor_PassesOnlyWithSelfPolicyAndAnUntrackedBuildOutputDllAsync(
        bool selfPolicy, string relative, bool tracked, bool finding) =>
        Assert.Equal(finding, await InTreeSuppressionIsAFindingAsync("CA1515", "SYS0001", selfPolicy, relative, tracked));

    // #841: with --self-policy the in-tree build output is trusted, but not a backslash spelling of its path: on Unix that names another file.
    [Theory]
    [InlineData("CA1515", "SYS0001", "src/Sy11a.Analyzers.Suppressors/bin\\Debug/netstandard2.0/Sy11a.Analyzers.Suppressors.dll")]
    [InlineData("CA1515", "SYS0001", "src/Sy11a.Analyzers.Suppressors/bin/Debug/netstandard2.0\\Sy11a.Analyzers.Suppressors.dll")]
    [InlineData("MA0182", "SYS0002", "src/Sy11a.Analyzers.Suppressors/bin\\Debug/netstandard2.0/Sy11a.Analyzers.Suppressors.dll")]
    public void OnUnix_TheInTreeSuppressorSpelledWithABackslash_IsNotTrustedEvenWithSelfPolicy(string ruleId, string suppressor, string relative)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string dll = _repo.WriteSource(relative, "x");
        _repo.SelfPolicy = true;

        string? message = RefusalMessage(ruleId, suppressor, _ => [dll]);

        Assert.Equal(Base(ruleId, suppressor) + SourceNotTrusted + $"; {dll.Replace("\\", "\\\\", StringComparison.Ordinal)} {BackslashReason}", message);
    }

    // #841 (M2): a clean spelling that is a link to ONE file whose name holds backslashes is not the trusted analyzer: the resolved name is no package shape on Unix.
    [Fact]
    public void OnUnix_ACleanLinkToAFileNamedWithBackslashes_IsNotTheTrustedMeziantouAnalyzer()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string clean = TrustedMeziantou;
        string target = Path.Combine(_repo.PackagesRoot, $@"meziantou.analyzer\{PackageLocation.MeziantouAnalyzerVersion}\analyzers\dotnet\roslyn4.7\cs\Meziantou.Analyzer.dll");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(clean)!);
        File.WriteAllText(target, "x");
        try
        {
            _ = File.CreateSymbolicLink(clean, target);
        }
        catch (IOException)
        {
            Assert.Skip("symbolic links cannot be created here");
        }

        string? message = RefusalMessage("IDE0058", "MAS0003", _ => [clean]);

        Assert.NotNull(message);
        Assert.StartsWith(Base("IDE0058", "MAS0003") + SourceNotTrusted, message, StringComparison.Ordinal);
    }

    // The package's own suppressors and the rule each is bound to.
    private static readonly (string Suppressor, string RuleId)[] _ownPairs =
    [
        ("SYS0001", "CA1515"), ("SYS0002", "MA0182"), ("SYS0003", "CA5391"), ("SYS0004", "CA1862"),
        ("SYS0005", "VSTHRD202"), ("SYS0006", "MA0053"), ("SYS0006", "CA1852"),
    ];

    public static TheoryData<string, string> OwnSuppressorPairs()
    {
        TheoryData<string, string> cases = [];
        foreach ((string suppressor, string ruleId) in _ownPairs)
        {
            cases.Add(suppressor, ruleId);
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(OwnSuppressorPairs))]
    public void OwnSuppressor_FromTheTrustedPackageLocation_PassesWithoutSelfPolicy(string suppressor, string ruleId) =>
        Assert.False(IsSuppressedFinding(ruleId, suppressor, r => r.HealthyAnalyzers()));

    [Theory]
    [MemberData(nameof(OwnSuppressorPairs))]
    public void OwnSuppressor_FromTheCacheOfAnotherPackageVersion_IsRefusedBecauseTheSourceIsNotTrusted(string suppressor, string ruleId)
    {
        string? message = RefusalMessage(
            ruleId,
            suppressor,
            r => [Path.Combine(r.PackagesRoot, "sy11a.analyzers", "0.0.1", "analyzers", "dotnet", "cs", "Sy11a.Analyzers.Suppressors.dll")]);

        Assert.Equal(Base(ruleId, suppressor) + SourceNotTrusted, message);
    }

    // Whether the suppression of ruleId by suppressor, loaded from the in-tree dll at relative, comes back as a finding.
    private async Task<bool> InTreeSuppressionIsAFindingAsync(
        string ruleId, string suppressor, bool selfPolicy, string relative, bool tracked)
    {
        string dll = _repo.WriteSource(relative, "x");
        if (tracked)
        {
            await _repo.TrackAsync(dll);
        }

        _repo.SelfPolicy = selfPolicy;
        _repo.AddSuppressed(ruleId, [dll], DiagSuppression.Suppressor(suppressor));
        return _repo.Build().Findings.Any(f => f.RuleId is "SY-SUPPRESS");
    }

    // The four trust rows of the in-tree suppressor dll, for each of the package's own suppressors after SYS0001.
    public static TheoryData<string, string, bool, string, bool, bool> InTreeTrustCases()
    {
        const string InTree = "src/Sy11a.Analyzers.Suppressors/bin/Debug/netstandard2.0/Sy11a.Analyzers.Suppressors.dll";
        const string Elsewhere = "src/Other/bin/Debug/netstandard2.0/Sy11a.Analyzers.Suppressors.dll";
        (bool SelfPolicy, string Relative, bool Tracked, bool Finding)[] rows =
            [(true, InTree, false, false), (false, InTree, false, true), (true, InTree, true, true), (true, Elsewhere, false, true)];
        (string Suppressor, string RuleId)[] pairs =
            [("SYS0002", "MA0182"), ("SYS0003", "CA5391"), ("SYS0004", "CA1862"), ("SYS0005", "VSTHRD202"), ("SYS0006", "MA0053"), ("SYS0006", "CA1852")];
        TheoryData<string, string, bool, string, bool, bool> cases = [];
        foreach ((string suppressor, string ruleId) in pairs)
        {
            foreach ((bool selfPolicy, string relative, bool tracked, bool finding) in rows)
            {
                cases.Add(suppressor, ruleId, selfPolicy, relative, tracked, finding);
            }
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(InTreeTrustCases))]
    public async Task OwnSuppressor_FromTheInTreeSuppressor_FollowsTheSameTrustRulesAsSys0001Async(
        string suppressor, string ruleId, bool selfPolicy, string relative, bool tracked, bool finding) =>
        Assert.Equal(finding, await InTreeSuppressionIsAFindingAsync(ruleId, suppressor, selfPolicy, relative, tracked));

    // #666: the refusal names every untrusted analyzer the project loads, ordinal-sorted on one line.
    [Fact]
    public void TwoUntrustedPackageAnalyzers_AreBothNamedInOrdinalOrder()
    {
        string pinned = TrustedMeziantou;

        string? message = RefusalMessage(
            "IDE0058",
            "MAS0003",
            r => [pinned, Path.Combine(r.PackagesRoot, "zeta.package", NotThePinnedVersion, "analyzers", "dotnet", "cs", "Zeta.dll"), Path.Combine(r.PackagesRoot, "alpha.package", NotThePinnedVersion, "analyzers", "dotnet", "cs", "Alpha.dll")]);

        Assert.Equal(
            Base("IDE0058", "MAS0003")
            + "; exemption refused: the project loads an untrusted analyzer </alpha.package/1.0.0/analyzers/dotnet/cs/Alpha.dll>, </zeta.package/1.0.0/analyzers/dotnet/cs/Zeta.dll>",
            message);
    }

    // #870: the spelling note names the suppressor's own dll, not an unrelated analyzer that comes first.
    [Fact]
    public void TheSourceNotTrustedNote_NamesTheSuppressorsOwnDllNotAnUnrelatedAnalyzer()
    {
        string unrelated = Path.Combine(_repo.PackagesRoot, "other.package", NotThePinnedVersion, "analyzers", "dotnet", "..", "cs", "Other.dll");
        string suppressor = Path.Combine(_repo.PackagesRoot, "meziantou.analyzer", PackageLocation.MeziantouAnalyzerVersion, "analyzers", "dotnet", "roslyn4.7", "..", "roslyn4.7", "cs", "Meziantou.Analyzer.dll");

        string? message = RefusalMessage("IDE0058", "MAS0003", _ => [unrelated, suppressor]);

        Assert.NotNull(message);
        Assert.StartsWith(Base("IDE0058", "MAS0003") + SourceNotTrusted, message, StringComparison.Ordinal);
        Assert.Contains(suppressor, message, StringComparison.Ordinal);
        Assert.DoesNotContain(unrelated, message, StringComparison.Ordinal);
    }

    // #1051: the analyzer paths are attacker-controlled; the SY-SUPPRESS message writes a line break and a backtick out.
    [Fact]
    public void AnUntrustedSpellingAnalyzerPathWithALineBreakAndABacktick_IsNeutralisedInTheMessage()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break cannot be part of a Windows path");

        string? message = RefusalMessage(
            "IDE0058",
            "MAS0003",
            r => [TrustedMeziantou, r.Root + "/tools/../Evil\n`x.dll"]);

        Assert.Equal(Base("IDE0058", "MAS0003") + UntrustedAnalyzer(_repo.Root + "/tools/../Evil\\u000A\\u0060x.dll") + $" ({SegmentReason})", message);
    }

    [Fact]
    public void AnUntrustedPackageAnalyzerPathWithALineBreakAndABacktick_IsNeutralisedInTheMessage()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break cannot be part of a Windows path");

        string? message = RefusalMessage(
            "IDE0058",
            "MAS0003",
            r => [TrustedMeziantou, Path.Combine(r.PackagesRoot, "evil\n`pkg", NotThePinnedVersion, "analyzers", "dotnet", "cs", "Evil.dll")]);

        Assert.Equal(UntrustedPackageAnalyzer(Base("IDE0058", "MAS0003"), "evil\\u000A\\u0060pkg/1.0.0/analyzers/dotnet/cs/Evil.dll"), message);
    }

    [Fact]
    public void TheSuppressorsOwnDllUnderAnUntrustedSpellingPathWithALineBreak_IsNeutralisedInTheNote()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a line break cannot be part of a Windows path");

        string? message = RefusalMessage("IDE0058", "MAS0003", r => [r.Root + "/to\nols/../Meziantou.Analyzer.dll"]);

        Assert.Equal(Base("IDE0058", "MAS0003") + SourceNotTrusted + $"; {_repo.Root}/to\\u000Aols/../Meziantou.Analyzer.dll {SegmentReason}", message);
    }

    // ---- Profile mode (#1351, #1352): the verified inject copy under <tempRoot>/policy/<id>/<version>/ ----

    private const string MeziantouInjectDll = "analyzers/dotnet/roslyn4.7/cs/Meziantou.Analyzer.dll";
    private const string OwnSuppressorInjectDll = "analyzers/dotnet/cs/Sy11a.Analyzers.Suppressors.dll";

    private InjectLayout Profile => _profile ??= new InjectLayout("sy11a-suppress-inject-");

    // The MAS suppressors and the rule each is bound to.
    private static readonly (string Suppressor, string RuleId)[] _masPairs =
        [("MAS0001", "CA1822"), ("MAS0002", "CA1822"), ("MAS0003", "IDE0058"), ("MAS0004", "CA1507")];

    private static readonly bool[] _bothTrusts = [true, false];

    // Every MAS pair, once with the lint-side trust roots valid and once with them invalid (a profile run on a dev box).
    public static TheoryData<string, string, bool> MasPairsUnderBothTrusts()
    {
        TheoryData<string, string, bool> cases = [];
        foreach ((string suppressor, string ruleId) in _masPairs)
        {
            foreach (bool validTrust in _bothTrusts)
            {
                cases.Add(suppressor, ruleId, validTrust);
            }
        }

        return cases;
    }

    // Invalid trust roots: no packages root and no .NET root, the way a profile run without a resolvable NuGet cache sees them.
    private void UseTrust(bool valid)
    {
        if (valid)
        {
            return;
        }

        _repo.Trust = new TrustRoots(string.Empty, string.Empty, sdkVersion: null, _repo.Root);
    }

    // Snapshots the run's packages as the profile-mode trust input, the way CheckPipeline does right after the inject write.
    private void SnapshotInject(IReadOnlyList<ResolvedPackage>? packages = null) =>
        _repo.Inject = Profile.Policy("inject.globalconfig", "hash", packages);

    // Lays one analyzer dll of a package below the run's policy root, snapshots the run and returns the dll's path.
    private string InjectDll(string id, string version, string relative)
    {
        ResolvedPackage package = Profile.AddPackage(id, version, [relative], []);
        SnapshotInject();
        return package.AnalyzerDlls[0];
    }

    // The refusal message of a MAS0003 suppression whose only analyzer is dll, under valid or invalid trust roots.
    private string? Mas0003InjectRefusal(bool validTrust, string dll)
    {
        UseTrust(validTrust);
        return RefusalMessage("IDE0058", "MAS0003", _ => [dll]);
    }

    // U1, U2 (#1351): the pinned Meziantou analyzer from the verified inject copy is the MAS suppressors' trusted source.
    [Theory]
    [MemberData(nameof(MasPairsUnderBothTrusts))]
    public void MasSuppressor_FromTheVerifiedInjectCopyAtThePinnedVersion_IsAccepted(string suppressor, string ruleId, bool validTrust)
    {
        string dll = InjectDll(PackageLocation.MeziantouAnalyzerPackageId, PackageLocation.MeziantouAnalyzerVersion, MeziantouInjectDll);
        UseTrust(validTrust);

        Assert.Null(RefusalMessage(ruleId, suppressor, _ => [dll]));
    }

    // U3: the inject copy of another Meziantou version is not the pinned analyzer.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mas0003_FromTheInjectCopyOfAnotherMeziantouVersion_IsRefusedBecauseTheSourceIsNotTrusted(bool validTrust)
    {
        string dll = InjectDll(PackageLocation.MeziantouAnalyzerPackageId, NotThePinnedMeziantouVersion, MeziantouInjectDll);

        Assert.Equal(Base("IDE0058", "MAS0003") + SourceNotTrusted, Mas0003InjectRefusal(validTrust, dll));
    }

    // U4: the build rewrote the verified dll after the snapshot.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mas0003_FromAnInjectCopyRewrittenAfterTheSnapshot_IsRefusedBecauseTheSourceIsNotTrusted(bool validTrust)
    {
        string dll = InjectDll(PackageLocation.MeziantouAnalyzerPackageId, PackageLocation.MeziantouAnalyzerVersion, MeziantouInjectDll);
        File.WriteAllText(dll, "a permissive copy");

        Assert.Equal(Base("IDE0058", "MAS0003") + SourceNotTrusted, Mas0003InjectRefusal(validTrust, dll));
    }

    // U5: a Meziantou dll that another policy package lists as its own analyzer is not the Meziantou package's.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mas0003_FromAMeziantouDllListedByTheRoslynatorInjectCopy_IsRefusedBecauseTheSourceIsNotTrusted(bool validTrust)
    {
        string dll = InjectDll("roslynator.analyzers", PackageLocation.RoslynatorAnalyzersVersion, MeziantouInjectDll);

        Assert.Equal(Base("IDE0058", "MAS0003") + SourceNotTrusted, Mas0003InjectRefusal(validTrust, dll));
    }

    // U5b: the Meziantou dll sits in the pinned Meziantou copy and is verified, but only the roslynator copy lists it:
    // it is not one of the Meziantou package's own analyzers.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mas0003_FromAMeziantouDllInsideTheMeziantouCopyButListedOnlyByRoslynator_IsRefusedBecauseTheSourceIsNotTrusted(bool validTrust)
    {
        ResolvedPackage meziantou = Profile.AddPackage(PackageLocation.MeziantouAnalyzerPackageId, PackageLocation.MeziantouAnalyzerVersion, ["analyzers/dotnet/roslyn4.7/cs/Meziantou.Analyzer.CodeFixers.dll"], []);
        string dll = Path.Combine(meziantou.PackageDirectory, MeziantouInjectDll);
        File.WriteAllText(dll, "dll " + MeziantouInjectDll);
        ResolvedPackage roslynator = new(
            new PolicyPackage("roslynator.analyzers", PackageLocation.RoslynatorAnalyzersVersion),
            Path.Combine(Profile.PolicyRoot, "roslynator.analyzers", PackageLocation.RoslynatorAnalyzersVersion),
            [],
            [dll]);
        SnapshotInject([meziantou, roslynator]);

        Assert.Contains(PathHelper.ResolveFinal(dll)!, _repo.Inject!.VerifiedAnalyzerPaths);
        Assert.Equal(Base("IDE0058", "MAS0003") + SourceNotTrusted, Mas0003InjectRefusal(validTrust, dll));
    }

    // U6: a dll dropped into the pinned package after the snapshot is not one of the package's verified analyzers.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mas0003_FromADllAddedToTheInjectCopyAfterTheSnapshot_IsRefusedBecauseTheSourceIsNotTrusted(bool validTrust)
    {
        string codeFixers = InjectDll(PackageLocation.MeziantouAnalyzerPackageId, PackageLocation.MeziantouAnalyzerVersion, "analyzers/dotnet/roslyn4.7/cs/Meziantou.Analyzer.CodeFixers.dll");
        string dll = Path.Combine(Path.GetDirectoryName(codeFixers)!, "Meziantou.Analyzer.dll");
        File.WriteAllText(dll, "dropped in by the build");

        Assert.Equal(Base("IDE0058", "MAS0003") + SourceNotTrusted, Mas0003InjectRefusal(validTrust, dll));
    }

    // U7: a policy/<id>/<version> layout outside the run's temp root is not this run's verified copy.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mas0003_FromAPinnedLayoutOutsideTheRunsTempRoot_IsRefusedBecauseTheSourceIsNotTrusted(bool validTrust)
    {
        ResolvedPackage elsewhere = InjectLayout.Lay(Path.Combine(Profile.Base, "elsewhere", "policy"), PackageLocation.MeziantouAnalyzerPackageId, PackageLocation.MeziantouAnalyzerVersion, [MeziantouInjectDll], []);
        SnapshotInject([elsewhere]);

        Assert.Equal(Base("IDE0058", "MAS0003") + SourceNotTrusted, Mas0003InjectRefusal(validTrust, elsewhere.AnalyzerDlls[0]));
    }

    // U8-U11 (#1352): where the own suppressor dll sits in the inject copy, and whether that place is its trusted source.
    public static TheoryData<string, string, string, string, string, bool> OwnSuppressorInjectPlacements()
    {
        (string Id, string Version, string Relative, bool Refused)[] placements =
        [
            // U8: the own dll in the Meziantou package, listed as one of its analyzers.
            (PackageLocation.MeziantouAnalyzerPackageId, PackageLocation.MeziantouAnalyzerVersion, OwnSuppressorInjectDll, true),
            // U9: the own package at a version that is not the audited one.
            (InjectLayout.Sy11aId, "9.9.9", OwnSuppressorInjectDll, true),
            // U10: the own package at the audited version, one folder deeper.
            (InjectLayout.Sy11aId, AuditedSdk.PackageVersion, "analyzers/dotnet/cs/sub/Sy11a.Analyzers.Suppressors.dll", true),
            // U11: the own package at the audited version, at the packed path.
            (InjectLayout.Sy11aId, AuditedSdk.PackageVersion, OwnSuppressorInjectDll, false),
        ];
        TheoryData<string, string, string, string, string, bool> cases = [];
        foreach ((string id, string version, string relative, bool refused) in placements)
        {
            foreach ((string suppressor, string ruleId) in _ownPairs)
            {
                cases.Add(suppressor, ruleId, id, version, relative, refused);
            }
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(OwnSuppressorInjectPlacements))]
    public void OwnSuppressor_FromTheInjectCopy_IsTrustedOnlyInTheOwnPackageAtTheAuditedVersionAndThePackedPath(
        string suppressor, string ruleId, string id, string version, string relative, bool refused)
    {
        string dll = InjectDll(id, version, relative);

        Assert.Equal(refused ? Base(ruleId, suppressor) + SourceNotTrusted : null, RefusalMessage(ruleId, suppressor, _ => [dll]));
    }

    // Two resolved inject packages with the suppressor's package id: the pinned one, and a second one at another version.
    public static TheoryData<string, string, string, string, string> DuplicateInjectPackages()
    {
        TheoryData<string, string, string, string, string> cases = [];
        cases.Add("MAS0003", "IDE0058", PackageLocation.MeziantouAnalyzerPackageId, PackageLocation.MeziantouAnalyzerVersion, MeziantouInjectDll);
        foreach ((string suppressor, string ruleId) in _ownPairs)
        {
            cases.Add(suppressor, ruleId, InjectLayout.Sy11aId, AuditedSdk.PackageVersion, OwnSuppressorInjectDll);
        }

        return cases;
    }

    // An ambiguous closure is not trusted, even when the pinned copy alone would be.
    [Theory]
    [MemberData(nameof(DuplicateInjectPackages))]
    public void Suppressor_FromTheInjectCopyWhenTwoPackagesCarryItsId_IsRefusedBecauseTheSourceIsNotTrusted(
        string suppressor, string ruleId, string id, string version, string relative)
    {
        string dll = InjectDll(id, version, relative);
        _ = Profile.AddPackage(id, "9.9.8", [relative], []);
        SnapshotInject();

        Assert.Equal(Base(ruleId, suppressor) + SourceNotTrusted, RefusalMessage(ruleId, suppressor, _ => [dll]));
    }
}
