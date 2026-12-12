using System.Security.Cryptography;
using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// What the report scans and what it leaves alone in profile mode (0006 R-023, R-060): the inject's own globalconfig is skipped
/// only as the exact file the gate wrote, and only its generated arch-owned lines are exempt; the policy copy counts as the
/// package only while it is the run's verified copy; anything else is judged as in 0001.
/// </summary>
public sealed class InjectTrustReportTests : IDisposable
{
    private const string NotApplied = "the package's Sy11a.Analyzers.globalconfig is not applied";

    private readonly InjectLayout _layout = new();
    private readonly TestRepo _repo = new();

    public InjectTrustReportTests()
    {
        (string Id, string Severity)[] rules =
        [
            .. ProfileRuleOwnership.ArchOwnedIds.Select(id => (id, "error")),
            ("SYA0003", "error"),
            ("CA1822", "error"),
        ];
        _repo.Catalog = TestRepo.CatalogOf(rules);
    }

    public void Dispose()
    {
        _repo.Dispose();
        _layout.Dispose();
    }

    private static string[] SeverityMessages(CheckReport report) =>
        [.. report.Findings.Where(f => string.Equals(f.RuleId, "SY-SEVERITY", StringComparison.Ordinal)).Select(f => f.Message).Order(StringComparer.Ordinal)];

    private static string[] ArchOwnedMessages() =>
        [.. ProfileRuleOwnership.ArchOwnedIds.Select(id => $"dotnet_diagnostic.{id}.severity = none lowers gated rule {id}").Order(StringComparer.Ordinal)];

    private static string Sha256Hex(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private (InjectFileWriter.WriteResult Write, InjectPolicy Inject) WriteAndSnapshot()
    {
        _ = _layout.AddSy11aPackage();
        InjectFileWriter.WriteResult write = InjectFileWriter.Write(_layout.TempRoot, _layout.Resolution, _layout.Workspace);
        Assert.False(write.Failed);
        return (write, _layout.Policy(write.GlobalConfigPath!, write.GlobalConfigHash!));
    }

    private CheckReport Scan(InjectPolicy? inject, params string[] configFiles)
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with { ConfigFiles = configFiles });
        _repo.Inject = inject;
        return _repo.Build();
    }

    private CheckReport ScanPackageProject(InjectPolicy? inject, string packageDirectory, string? recordedVersion, string mainConfig)
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            Properties = InjectLayout.Project(packageDirectory, recordedVersion).Properties,
            ConfigFiles = [mainConfig],
        });
        _repo.Inject = inject;
        return _repo.Build();
    }

    // ---- 13: the inject globalconfig is skipped by exact real path and matching content hash ----

    [Fact]
    public void TheInjectGlobalConfig_AsTheGateWroteIt_IsNotReported()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = WriteAndSnapshot();

        CheckReport report = Scan(inject, write.GlobalConfigPath!);

        Assert.Empty(SeverityMessages(report));
    }

    // The gate's file as the snapshot holds it, claimed under a path spelled through a link cycle: the path and the hash both
    // say "the gate's file", but a path that cannot be resolved is never the exact real path, so the file is scanned.
    [Fact]
    public void TheInjectGlobalConfig_WhenItsPathIsALinkCycle_IsReportedLineByLine()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = WriteAndSnapshot();
        _ = LinkCycle.In(_layout.Base);
        string cyclic = Path.Combine(_layout.Base, "a", "sy11a.inject.globalconfig");
        ConfigFileSnapshot snapshot = new();
        snapshot.Add(cyclic, File.ReadAllBytes(write.GlobalConfigPath!));
        _repo.ConfigFiles = snapshot;

        CheckReport report = Scan(inject with { InjectGlobalConfigPath = cyclic }, cyclic);

        Assert.Equal(ArchOwnedMessages(), SeverityMessages(report));
    }

    [Fact]
    public void TheSamePathWithDifferentContent_IsReportedLineByLine()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = WriteAndSnapshot();
        File.WriteAllText(write.GlobalConfigPath!, File.ReadAllText(write.GlobalConfigPath!).Replace("global_level = 300", "global_level = 301", StringComparison.Ordinal));

        CheckReport report = Scan(inject, write.GlobalConfigPath!);

        Assert.Equal(ArchOwnedMessages(), SeverityMessages(report));
    }

    // Issue #591: with a scan-time snapshot, the snapshot's hash (not the disk) says whether this is the gate's file.
    [Fact]
    public void TheInjectGlobalConfig_WithTheSnapshotHoldingTheWrittenBytes_IsNotReported_WhateverTheDiskNowHolds()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = WriteAndSnapshot();
        ConfigFileSnapshot snapshot = new();
        snapshot.Add(write.GlobalConfigPath!, File.ReadAllBytes(write.GlobalConfigPath!));
        File.WriteAllText(write.GlobalConfigPath!, "is_global = true\ndotnet_diagnostic.CA1822.severity = none\n");
        _repo.ConfigFiles = snapshot;

        CheckReport report = Scan(inject, write.GlobalConfigPath!);

        Assert.Empty(SeverityMessages(report));
    }

    [Fact]
    public void TheInjectGlobalConfig_WithTheSnapshotHoldingOtherBytes_IsReported_WhileTheDiskIsTheWrittenFile()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = WriteAndSnapshot();
        ConfigFileSnapshot snapshot = new();
        snapshot.Add(write.GlobalConfigPath!, Encoding.UTF8.GetBytes("is_global = true\ndotnet_diagnostic.CA1822.severity = none\n"));
        _repo.ConfigFiles = snapshot;

        CheckReport report = Scan(inject, write.GlobalConfigPath!);

        Assert.Equal<string>(["dotnet_diagnostic.CA1822.severity = none lowers gated rule CA1822"], SeverityMessages(report), StringComparer.Ordinal);
    }

    [Fact]
    public void TheInjectGlobalConfig_ThatTheSnapshotDoesNotHold_IsNotExempt()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = WriteAndSnapshot();
        _repo.ConfigFiles = new ConfigFileSnapshot();

        CheckReport report = Scan(inject, write.GlobalConfigPath!);

        Assert.Equal(ArchOwnedMessages(), SeverityMessages(report));
    }

    [Fact]
    public void AnotherFileWithTheSameNameAndTheSameBytes_IsReported()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = WriteAndSnapshot();
        string copy = Path.Combine(Directory.CreateDirectory(Path.Combine(_layout.Base, "copy-elsewhere")).FullName, "sy11a.inject.globalconfig");
        File.Copy(write.GlobalConfigPath!, copy);

        CheckReport report = Scan(inject, write.GlobalConfigPath!, copy);

        Assert.Equal(ArchOwnedMessages(), SeverityMessages(report));
        Assert.All(report.Findings.Where(f => string.Equals(f.RuleId, "SY-SEVERITY", StringComparison.Ordinal)), f => Assert.Contains("copy-elsewhere", f.Path, StringComparison.Ordinal));
    }

    [Fact]
    public void ASymbolicLinkToTheInjectGlobalConfig_IsTheSameRealFile()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a symlink needs a privilege on Windows");
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = WriteAndSnapshot();
        string link = Path.Combine(_layout.Base, "link.globalconfig");
        _ = File.CreateSymbolicLink(link, write.GlobalConfigPath!);

        CheckReport report = Scan(inject, link);

        Assert.Empty(SeverityMessages(report));
    }

    [Fact]
    public void WithoutAnInjectPolicy_TheSameFileIsReported()
    {
        (InjectFileWriter.WriteResult write, _) = WriteAndSnapshot();

        CheckReport report = Scan(inject: null, write.GlobalConfigPath!);

        Assert.Equal(ArchOwnedMessages(), SeverityMessages(report));
    }

    // ---- issue #478: in dotnet mode the compiler must have read the bytes the gate wrote ----

    private CheckReport ScanWithCompileTimeHashes(InjectPolicy inject, string configFile, params (string Path, string Hash)[] compileTimeHashes)
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            ConfigFiles = [configFile],
            InputFileHashes = compileTimeHashes.ToDictionary(h => h.Path, h => h.Hash, StringComparer.Ordinal),
        });
        _repo.Inject = inject;
        return _repo.Build();
    }

    [Fact]
    public void InDotnetMode_TheInjectGlobalConfigWithAMatchingCompileTimeHash_IsNotReported()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = WriteAndSnapshot();
        inject = inject with { RequireCompileTimeHashes = true };

        CheckReport report = ScanWithCompileTimeHashes(inject, write.GlobalConfigPath!, (write.GlobalConfigPath!, write.GlobalConfigHash!.ToUpperInvariant()));

        Assert.Empty(SeverityMessages(report));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InDotnetMode_TheInjectGlobalConfigWithADifferentOrMissingCompileTimeHash_IsReportedLineByLine(bool recordAnEntry)
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = WriteAndSnapshot();
        inject = inject with { RequireCompileTimeHashes = true };
        (string, string)[] hashes = recordAnEntry ? [(write.GlobalConfigPath!, Sha256Hex("a different file"))] : [];

        CheckReport report = ScanWithCompileTimeHashes(inject, write.GlobalConfigPath!, hashes);

        Assert.Equal(ArchOwnedMessages(), SeverityMessages(report));
    }

    [Fact]
    public void InMsBuildMode_TheInjectGlobalConfig_IsNotReported_WhateverTheCompileTimeHash()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = WriteAndSnapshot();

        CheckReport report = ScanWithCompileTimeHashes(inject, write.GlobalConfigPath!, (write.GlobalConfigPath!, Sha256Hex("a different file")));

        Assert.Empty(SeverityMessages(report));
    }

    // ---- 14: inside that file only the generated arch-owned `severity = none` lines are exempt ----

    [Fact]
    public void InsideTheInjectGlobalConfig_OnlyTheGeneratedArchOwnedNoneLinesAreExempt()
    {
        _ = _layout.AddSy11aPackage();
        string path = Path.Combine(_layout.TempRoot, "tampered.globalconfig");
        string content = string.Join(
            '\n',
            "# the gate's file, with extra lines",
            "is_global = true",
            "global_level = 300",
            "dotnet_diagnostic.SYA0101.severity = none",
            "dotnet_diagnostic.SYA0102.severity = suggestion",
            "dotnet_diagnostic.CA1822.severity = none",
            "dotnet_diagnostic.SYA0003.severity = none",
            "dotnet_analyzer_diagnostic.severity = none",
            "[*.cs]",
            "dotnet_diagnostic.SYA0103.severity = none") + "\n";
        File.WriteAllText(path, content);
        InjectPolicy inject = _layout.Policy(path, Sha256Hex(content));

        CheckReport report = Scan(inject, path);

        Assert.Equal(
            [
                "dotnet_analyzer_diagnostic.severity = none lowers every rule it covers",
                "dotnet_diagnostic.CA1822.severity = none lowers gated rule CA1822",
                "dotnet_diagnostic.SYA0003.severity = none lowers gated rule SYA0003",
                "dotnet_diagnostic.SYA0102.severity = suggestion lowers gated rule SYA0102",
                "dotnet_diagnostic.SYA0103.severity = none lowers gated rule SYA0103",
            ],
            SeverityMessages(report));
    }

    [Theory]
    [InlineData("dotnet_diagnostic.SYA0101.severity", "none", true)]
    [InlineData("dotnet_diagnostic.SYA1201.severity", "NONE", true)]
    [InlineData("dotnet_diagnostic.SYA0101.severity", " none ", true)]
    [InlineData("dotnet_diagnostic.SYA0101.severity", "suggestion", false)]
    [InlineData("dotnet_diagnostic.SYA0101.severity", "warning", false)]
    [InlineData("dotnet_diagnostic.SYA0003.severity", "none", false)]
    [InlineData("dotnet_diagnostic.SYA0901.severity", "none", false)]
    [InlineData("dotnet_diagnostic.CA1822.severity", "none", false)]
    [InlineData("dotnet_analyzer_diagnostic.severity", "none", false)]
    [InlineData("dotnet_analyzer_diagnostic.category-Design.severity", "none", false)]
    [InlineData("is_global", "none", false)]
    public void TheExemptionPredicate_AcceptsOnlyANoneValueOfAnArchOwnedId(string key, string value, bool exempt) =>
        Assert.Equal(exempt, ConfigFileScanner.IsExemptInjectSeverityLine(isInjectGlobalConfig: true, key, value, inSection: false, ProfileRuleOwnership.ArchOwnedIds));

    [Fact]
    public void TheExemptionPredicate_RefusesASectionLine_AFileThatIsNotTheInjectFile_AndAMissingIdList()
    {
        const string key = "dotnet_diagnostic.SYA0101.severity";

        Assert.False(ConfigFileScanner.IsExemptInjectSeverityLine(isInjectGlobalConfig: true, key, "none", inSection: true, ProfileRuleOwnership.ArchOwnedIds));
        Assert.False(ConfigFileScanner.IsExemptInjectSeverityLine(isInjectGlobalConfig: false, key, "none", inSection: false, ProfileRuleOwnership.ArchOwnedIds));
        Assert.False(ConfigFileScanner.IsExemptInjectSeverityLine(isInjectGlobalConfig: true, key, "none", inSection: false, archOwnedIds: null));
        Assert.False(ConfigFileScanner.IsExemptInjectSeverityLine(isInjectGlobalConfig: true, key, "none", inSection: false, archOwnedIds: []));
    }

    // ---- 12: the same layout elsewhere stays untrusted, so the 0001 findings still appear ----

    [Fact]
    public void TheRunsVerifiedCopy_AppliesThePackage()
    {
        (_, InjectPolicy inject) = WriteAndSnapshot();
        ResolvedPackage sy11a = _layout.Packages[0];

        CheckReport report = ScanPackageProject(inject, Path.Combine(sy11a.PackageDirectory, "buildTransitive"), InjectLayout.Sy11aVersion, sy11a.BuildTransitiveFiles[2]);

        Assert.DoesNotContain(report.Findings, f => string.Equals(f.Message, NotApplied, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("elsewhere")]
    [InlineData("repository")]
    public void TheSameLayoutOutsideTheRun_DoesNotApplyThePackage(string location)
    {
        (_, InjectPolicy inject) = WriteAndSnapshot();
        string root = location is "repository" ? Path.Combine(_layout.Repository, "policy") : Path.Combine(_layout.Base, "elsewhere");
        ResolvedPackage copy = InjectLayout.Lay(root, InjectLayout.Sy11aId, InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, InjectLayout.Sy11aBuildTransitive);

        CheckReport report = ScanPackageProject(inject, Path.Combine(copy.PackageDirectory, "buildTransitive"), InjectLayout.Sy11aVersion, copy.BuildTransitiveFiles[2]);

        Assert.Contains(report.Findings, f => string.Equals(f.RuleId, "SY-BUILDPROP", StringComparison.Ordinal) && string.Equals(f.Message, NotApplied, StringComparison.Ordinal));
    }

    // ---- 15: a recorded version that differs from the resolved one fails closed ----

    [Theory]
    [InlineData("9.9.9")]
    [InlineData("1.2.3-other")]
    [InlineData("1.2")]
    public void ARecordedVersionThatDiffersFromTheResolvedOne_IsReportedAsNotApplied(string recorded)
    {
        (_, InjectPolicy inject) = WriteAndSnapshot();
        ResolvedPackage sy11a = _layout.Packages[0];

        CheckReport report = ScanPackageProject(inject, Path.Combine(sy11a.PackageDirectory, "buildTransitive"), recorded, sy11a.BuildTransitiveFiles[2]);

        Assert.Contains(report.Findings, f => string.Equals(f.RuleId, "SY-BUILDPROP", StringComparison.Ordinal) && string.Equals(f.Message, NotApplied, StringComparison.Ordinal));
    }

    // ---- 16: a verified policy file that changed is scanned like any consumer file ----

    [Fact]
    public void AVerifiedConfigWithALoweringLine_IsNotScanned_AsLongAsItIsTheVerifiedCopy()
    {
        ResolvedPackage sy11a = _layout.AddSy11aPackage();
        File.WriteAllText(sy11a.BuildTransitiveFiles[2], "is_global = true\nglobal_level = 100\ndotnet_diagnostic.CA1822.severity = none\n");
        InjectFileWriter.WriteResult write = InjectFileWriter.Write(_layout.TempRoot, _layout.Resolution, _layout.Workspace);
        InjectPolicy inject = _layout.Policy(write.GlobalConfigPath!, write.GlobalConfigHash!);

        CheckReport report = ScanPackageProject(inject, Path.Combine(sy11a.PackageDirectory, "buildTransitive"), InjectLayout.Sy11aVersion, sy11a.BuildTransitiveFiles[2]);

        Assert.Empty(SeverityMessages(report));
    }

    [Fact]
    public void AVerifiedConfigChangedAfterTheSnapshot_IsScannedAndItsLoweringLineIsReported()
    {
        ResolvedPackage sy11a = _layout.AddSy11aPackage();
        InjectFileWriter.WriteResult write = InjectFileWriter.Write(_layout.TempRoot, _layout.Resolution, _layout.Workspace);
        InjectPolicy inject = _layout.Policy(write.GlobalConfigPath!, write.GlobalConfigHash!);
        File.WriteAllText(sy11a.BuildTransitiveFiles[2], "is_global = true\nglobal_level = 100\ndotnet_diagnostic.CA1822.severity = none\n");

        CheckReport report = ScanPackageProject(inject, Path.Combine(sy11a.PackageDirectory, "buildTransitive"), InjectLayout.Sy11aVersion, sy11a.BuildTransitiveFiles[2]);

        Assert.Equal(["dotnet_diagnostic.CA1822.severity = none lowers gated rule CA1822"], SeverityMessages(report));
        Assert.Contains(report.Findings, f => string.Equals(f.Message, NotApplied, StringComparison.Ordinal));
    }
}
