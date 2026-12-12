using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Which package files the gate trusts: decided lint-side from the trust roots and the content hashes, never from what the build recorded.
/// </summary>
public sealed class TrustTests : IDisposable
{
    private const string NotApplied = "the package's Sy11a.Analyzers.globalconfig is not applied";

    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private static Dictionary<string, string> With(CompiledProject project, string name, string value) =>
        With(project.Properties, name, value);

    private static Dictionary<string, string> With(IReadOnlyDictionary<string, string> properties, string name, string value)
    {
        Dictionary<string, string> copy = new(properties, StringComparer.OrdinalIgnoreCase)
        {
            [name] = value,
        };
        return copy;
    }

    private CompiledProject AddApp(Func<CompiledProject, CompiledProject>? configure = null)
    {
        return _repo.AddScanned("App", "net10.0", p =>
        {
            CompiledProject withPath = p with { ProjectPath = _repo.FullPath("src/App/App.csproj") };
            return configure is null ? withPath : configure(withPath);
        });
    }

    private string InstallInTreePackage()
    {
        string inTree = _repo.FullPath("src/Sy11a.Analyzers/buildTransitive");
        TestRepo.InstallPackageFiles(inTree);
        return inTree;
    }

    [Fact]
    public void HealthyPackageAtTheTrustedLocation_HasNoFindings()
    {
        _ = AddApp();

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void LookAlikeGlobalConfigInTheRepository_IsScannedAndDoesNotCountAsApplied()
    {
        string lookAlike = _repo.WriteSource("buildTransitive/Sy11a.Analyzers.globalconfig",
            "is_global = true",
            "dotnet_diagnostic.CA1861.severity = none");
        _repo.Catalog = TestRepo.CatalogOf(("CA1861", "error"));
        _ = AddApp(p => p with
        {
            ConfigFiles = [lookAlike],
            Properties = With(p, "Sy11aAnalyzersPackageDir", Path.GetDirectoryName(lookAlike)!),
        });

        CheckReport report = _repo.Build();

        Finding lowering = Assert.Single(report.Findings, f => f.RuleId is "SY-SEVERITY");
        Assert.Equal("buildTransitive/Sy11a.Analyzers.globalconfig:2:1", FindingFormat.Where(lowering));
        Assert.Contains(report.Findings, f => f.RuleId is "SY-BUILDPROP" && f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
    }

    [Fact]
    public void PackageConfigEditedInThePackagesRoot_IsNotTrustedForTheSameVersion()
    {
        File.AppendAllText(_repo.MainConfigPath, "\ndotnet_diagnostic.CA1861.severity = none\n");
        _repo.Catalog = TestRepo.CatalogOf(("CA1861", "error"));
        _ = AddApp();

        CheckReport report = _repo.Build();

        Assert.Contains(report.Findings, f => f.RuleId is "SY-BUILDPROP" && f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
        Assert.Contains(report.Findings, f => f.RuleId is "SY-SEVERITY" && f.Message.Contains("lowers gated rule CA1861", StringComparison.Ordinal));
    }

    [Fact]
    public void PackageTestProjectsConfigEditedInThePackagesRoot_AlsoBreaksTheTrust()
    {
        File.AppendAllText(Path.Combine(_repo.PackageDir, "Sy11a.Analyzers.TestProjects.globalconfig"), "\n# edited\n");
        _ = AddApp();

        Assert.Contains(_repo.Build().Findings, f => f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
    }

    [Fact]
    public void PackageOfAnotherVersionInThePackagesRoot_IsNotTrusted()
    {
        string otherDir = Path.Combine(_repo.PackagesRoot, "sy11a.analyzers", "0.0.1", "buildTransitive");
        TestRepo.InstallPackageFiles(otherDir);
        _ = AddApp(p => p with
        {
            Properties = With(With(p, "Sy11aAnalyzersPackageDir", otherDir), "Sy11aAnalyzersVersion", "0.0.1"),
            ConfigFiles = [Path.Combine(otherDir, "Sy11a.Analyzers.globalconfig")],
        });

        Assert.Contains(_repo.Build().Findings, f => f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
    }

    [Fact]
    public void RecordedPackageDirThatIsNotTheConfigsDirectory_DoesNotApplyTheConfig()
    {
        string elsewhere = _repo.WriteSource("tools/Sy11a.Analyzers.globalconfig", "is_global = true");
        _ = AddApp(p => p with { ConfigFiles = [elsewhere] });

        Assert.Contains(_repo.Build().Findings, f => f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
    }

    [Fact]
    public void PackageDirWithADotDotSegment_IsNotTrusted()
    {
        string sneaky = _repo.PackageDir + "/../buildTransitive";
        _ = AddApp(p => p with { Properties = With(p, "Sy11aAnalyzersPackageDir", sneaky) });

        Assert.Contains(_repo.Build().Findings, f => f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/../buildTransitive", "contains a '.' or '..' segment", false)]
    [InlineData("\\buildTransitive", "contains '\\', which is not a path separator on this platform", true)]
    public void PackageDirWithAnUntrustedSpelling_IsNotAppliedNamingThePathAndTheReason(string tail, string reason, bool unixOnly)
    {
        Assert.SkipWhen(unixOnly && OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string spelled = _repo.PackageDir + tail;
        _ = AddApp(p => p with { Properties = With(p, "Sy11aAnalyzersPackageDir", spelled) });

        // The fixture also records the property in the repo's build files, which is a second, separate SY-BUILDPROP finding.
        Finding finding = Assert.Single(
            _repo.Build().Findings,
            f => f.RuleId is "SY-BUILDPROP" && f.Message.StartsWith(NotApplied, StringComparison.Ordinal));

        Assert.Equal($"{NotApplied}; {spelled.Replace("\\", "\\\\", StringComparison.Ordinal)} {reason}", finding.Message);
    }

    // #867: the machine's own root spelled through a `..` segment (the MSBuildBinPath keeps it into the NetCoreRoot) is refused, not collapsed into the trusted root.
    [Theory]
    [InlineData("NuGetPackageRoot")]
    [InlineData("NetCoreRoot")]
    public void RecordedRootSpelledWithDotDot_IsBuildPropNamingThePathAndTheReason(string name)
    {
        string trusted = name is "NuGetPackageRoot" ? _repo.PackagesRoot : _repo.NetCoreRoot;
        string spelled = Path.Combine(trusted, "x", "..") + "/";
        _ = AddApp(p => p with { Properties = With(p, name, spelled) });

        Finding finding = Assert.Single(_repo.Build().Findings, f => f.Message.StartsWith(name + " points elsewhere", StringComparison.Ordinal));

        Assert.Equal("SY-BUILDPROP", finding.RuleId);
        Assert.Equal(
            $"{name} points elsewhere than the machine's {name.ToLowerInvariant()}; {spelled} contains a '.' or '..' segment",
            finding.Message);
    }

    // #867: ConfigFiles holds the collapsed path; RawConfigSpellings carries the spelling the build recorded.
    [Fact]
    public void PackageGlobalConfigRecordedWithADotDotSpelling_IsNotTheTrustedPackageFile()
    {
        string spelled = Path.Combine(_repo.PackageDir, "sub", "..", "Sy11a.Analyzers.globalconfig");
        _ = AddApp(p => p with
        {
            ConfigFiles = [_repo.MainConfigPath],
            RawConfigSpellings = new Dictionary<string, string>(StringComparer.Ordinal) { [_repo.MainConfigPath] = spelled },
        });

        CheckReport report = _repo.Build();

        Assert.Contains(report.Findings, f => f.RuleId is "SY-BUILDPROP" && f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
    }

    // #867: the kept-raw main policy config gets both reports: the scanner's "is not scanned" and the policy "not applied".
    [Fact]
    public void KeptRawMainPolicyGlobalConfig_GivesBothTheNotScannedAndTheNotAppliedFinding()
    {
        string spelled = Path.Combine(_repo.PackageDir, "sub", "..", "Sy11a.Analyzers.globalconfig");
        _ = AddApp(p => p with
        {
            ConfigFiles = [_repo.MainConfigPath],
            RawConfigSpellings = new Dictionary<string, string>(StringComparer.Ordinal) { [_repo.MainConfigPath] = spelled },
        });

        CheckReport report = _repo.Build();

        Assert.Contains(report.Findings, f => f.RuleId is "SY-SEVERITY"
            && f.Message == spelled + " is not scanned: contains a '.' or '..' segment");
        Assert.Contains(report.Findings, f => f.RuleId is "SY-BUILDPROP" && f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
    }

    [Fact]
    public void PackageGlobalConfigWithARawSpellingThatIsClean_IsStillTrusted()
    {
        _ = AddApp(p => p with
        {
            RawConfigSpellings = new Dictionary<string, string>(StringComparer.Ordinal) { ["/unrelated/other.globalconfig"] = "/unrelated/sub/../other.globalconfig" },
        });

        Assert.Empty(_repo.Build().Findings);
    }

    // #867: intake keeps the spelling of a package config that a link (or a missing directory) precedes a `..` of, in RawConfigSpellings.
    [Theory]
    [InlineData("link")]
    [InlineData("missing")]
    public void OnUnix_PackageGlobalConfigSpelledWithADotDotThatIntakeKeptRaw_IsNotTheTrustedPackageFile(string kind)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        string spelled = _repo.PackageSpellingBehind(kind, "Sy11a.Analyzers.globalconfig");
        string intake = TrustPathProbe.Of(spelled, projectDirectory: null);
        _ = AddApp(p => p with
        {
            ConfigFiles = [_repo.MainConfigPath],
            RawConfigSpellings = new Dictionary<string, string>(StringComparer.Ordinal) { [_repo.MainConfigPath] = intake },
        });

        Assert.Equal(spelled, intake);
        Finding finding = Assert.Single(
            _repo.Build().Findings,
            f => f.RuleId is "SY-BUILDPROP" && f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
        Assert.Contains("contains a '.' or '..' segment", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OnUnix_PackageGlobalConfigSpelledWithADotDotAndNoLink_IsTheTrustedPackageFileAfterIntake()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the expected values are Unix paths");
        _ = Directory.CreateDirectory(Path.Combine(_repo.PackageDir, "sub"));
        string intake = TrustPathProbe.Of(_repo.PackageDir + "/sub/../Sy11a.Analyzers.globalconfig", projectDirectory: null);

        Assert.Equal(_repo.MainConfigPath, intake);
        _ = AddApp(p => p with { ConfigFiles = [intake] });

        Assert.Empty(_repo.Build().Findings);
    }

    // M-3 (#962 review): the cache-root trust's hash read follows the run's EFFECTIVE packages root: the build records
    // the host spelling (the $HOME/.nuget path the sandbox mounted), but when the .nuget throwaway covered the host's
    // root, the package's bytes live at the throwaway's spelling and the real root is empty of them by construction -
    // a read at the host spelling would refuse the very package the restore wrote.
    [Fact]
    public void CachePackageDirWhoseBytesAreOnlyAtTheEffectivePackagesRoot_IsStillTrusted()
    {
        string effectivePackages = Path.Combine(_repo.Outside, "run", "restore-home", ".nuget", "packages");
        TestRepo.InstallPackageFiles(Path.Combine(effectivePackages, "sy11a.analyzers", AuditedSdk.PackageVersion, "buildTransitive"));
        Directory.Delete(_repo.PackageDir, recursive: true);
        // The throwaway holds the bytes; the recorded path of the production list is empty of them. The compiler's own
        // hash of the list decides, like the real run's live logger records it.
        string recorded = Path.Combine(_repo.PackageDir, TestRepo.ProductionListName);
        _repo.Trust = _repo.Trust.WithEffectivePackagesRoot(effectivePackages);
        _ = AddApp(p => p with { InputFileHashes = new Dictionary<string, string>(StringComparer.Ordinal) { [recorded] = AuditedSdk.ProductionListHash } });

        Assert.Empty(_repo.Build().Findings);
    }

    // Without the live logger there is no compile-time hash: the disk read of a list must follow the run's effective
    // packages root, like the config files' scan-time read does, not the host spelling the build recorded.
    [Fact]
    public void ProductionListWhoseBytesAreOnlyAtTheEffectivePackagesRootAndNoCompileTimeHash_IsStillTrusted()
    {
        string effectivePackages = Path.Combine(_repo.Outside, "run", "restore-home", ".nuget", "packages");
        TestRepo.InstallPackageFiles(Path.Combine(effectivePackages, "sy11a.analyzers", AuditedSdk.PackageVersion, "buildTransitive"));
        Directory.Delete(_repo.PackageDir, recursive: true);
        _repo.Trust = _repo.Trust.WithEffectivePackagesRoot(effectivePackages);
        _ = AddApp();

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void BrokenTrustRoots_TrustNothing()
    {
        _repo.Trust = new TrustRoots(string.Empty, string.Empty, sdkVersion: null, _repo.Root);
        _ = AddApp();

        CheckReport report = _repo.Build();

        Assert.Contains(report.Findings, f => f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
        Assert.DoesNotContain(report.Findings, f => f.RuleId is "SY-NOPOLICY");
    }

    [Fact]
    public void RecordedNuGetPackageRootThatDiffersFromTheLintSideRoot_IsBuildPropAtTheProject()
    {
        _ = AddApp(p => p with { Properties = With(p, "NuGetPackageRoot", _repo.FullPath("packages")) });

        CheckReport report = _repo.Build();

        Finding finding = Assert.Single(report.Findings, f => f.Message.StartsWith("NuGetPackageRoot points elsewhere", StringComparison.Ordinal));
        Assert.Equal("SY-BUILDPROP", finding.RuleId);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void RecordedNetCoreRootThatDiffersFromTheLintSideRoot_IsBuildPropAtTheProject()
    {
        _ = AddApp(p => p with { Properties = With(p, "NetCoreRoot", _repo.FullPath("dotnet")) });

        Finding finding = Assert.Single(_repo.Build().Findings, f => f.Message.StartsWith("NetCoreRoot points elsewhere", StringComparison.Ordinal));

        Assert.Equal("SY-BUILDPROP", finding.RuleId);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    // #841: the machine's own root with its last '/' replaced by a backslash names another directory on Unix, not the same root.
    [Theory]
    [InlineData("NuGetPackageRoot")]
    [InlineData("NetCoreRoot")]
    public void OnUnix_RecordedRootSpelledWithABackslash_IsBuildPropNamingThePathAndTheReason(string name)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string trusted = name is "NuGetPackageRoot" ? _repo.PackagesRoot : _repo.NetCoreRoot;
        int slash = trusted.LastIndexOf('/', StringComparison.Ordinal);
        string spelled = $"{trusted.AsSpan(0, slash)}\\{trusted.AsSpan(slash + 1)}";
        _ = AddApp(p => p with { Properties = With(p, name, spelled) });

        Finding finding = Assert.Single(_repo.Build().Findings, f => f.Message.StartsWith(name + " points elsewhere", StringComparison.Ordinal));

        Assert.Equal("SY-BUILDPROP", finding.RuleId);
        Assert.Equal(
            $"{name} points elsewhere than the machine's {name.ToLowerInvariant()}; {spelled.Replace("\\", "\\\\", StringComparison.Ordinal)} contains '\\', which is not a path separator on this platform",
            finding.Message);
    }

    // #841: the project-file fallback is skipped only for the trusted root's own spelling; a backslash spelling still gets the "must not record it" finding.
    [Theory]
    [InlineData("NuGetPackageRoot")]
    [InlineData("NetCoreRoot")]
    public void OnUnix_RecordedRootSpelledWithABackslash_IsNotSuppressedAsTheTrustedValueAtTheProjectFile(string name)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on Windows");
        string trusted = name is "NuGetPackageRoot" ? _repo.PackagesRoot : _repo.NetCoreRoot;
        int slash = trusted.LastIndexOf('/', StringComparison.Ordinal);
        string spelled = $"{trusted.AsSpan(0, slash)}\\{trusted.AsSpan(slash + 1)}";
        _ = AddApp(p => p with { Properties = With(p, name, spelled) });

        CheckReport report = _repo.Build();

        Finding finding = Assert.Single(report.Findings, f => f.Message.StartsWith($"{name} is '", StringComparison.Ordinal));
        Assert.Equal("SY-BUILDPROP", finding.RuleId);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void RecordedRootsWithATrailingSlash_AreTheSameRoots()
    {
        _ = AddApp(p => p with
        {
            Properties = With(With(p, "NuGetPackageRoot", _repo.PackagesRoot + "/"), "NetCoreRoot", _repo.NetCoreRoot + "/"),
        });

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void InTreePackageDir_IsTrustedOnlyWithSelfPolicy()
    {
        // A repository that creates src/Sy11a.Analyzers/buildTransitive gets no self trust unless --self-policy says so.
        string inTree = InstallInTreePackage();
        _ = AddApp(p => p with
        {
            Properties = With(p, "Sy11aAnalyzersPackageDir", inTree),
            ConfigFiles = [Path.Combine(inTree, "Sy11a.Analyzers.globalconfig")],
        });

        Assert.Contains(_repo.Build().Findings, f => f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
    }

    [Fact]
    public void InTreePackageDirWithSelfPolicy_IsTrustedWhenTheHashesMatch()
    {
        string inTree = InstallInTreePackage();
        _repo.SelfPolicy = true;
        _ = AddApp(p => p with
        {
            Properties = With(p, "Sy11aAnalyzersPackageDir", inTree),
            ConfigFiles = [Path.Combine(inTree, "Sy11a.Analyzers.globalconfig")],
        });

        Assert.DoesNotContain(_repo.Build().Findings, f => f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
    }

    [Fact]
    public void InTreePackageDirWithSelfPolicy_IsNotTrustedWhenAFileWasEdited()
    {
        string inTree = InstallInTreePackage();
        string config = Path.Combine(inTree, "Sy11a.Analyzers.globalconfig");
        File.AppendAllText(config, "\n# edited\n");
        _repo.SelfPolicy = true;
        _ = AddApp(p => p with { Properties = With(p, "Sy11aAnalyzersPackageDir", inTree), ConfigFiles = [config] });

        Assert.Contains(_repo.Build().Findings, f => f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
    }

    [Fact]
    public void InTreePackageDirWithSelfPolicy_IsNotTrustedForAnotherVersion()
    {
        string inTree = InstallInTreePackage();
        _repo.SelfPolicy = true;
        _ = AddApp(p => p with
        {
            Properties = With(With(p, "Sy11aAnalyzersPackageDir", inTree), "Sy11aAnalyzersVersion", "0.0.1"),
            ConfigFiles = [Path.Combine(inTree, "Sy11a.Analyzers.globalconfig")],
        });

        Assert.Contains(_repo.Build().Findings, f => f.Message.StartsWith(NotApplied, StringComparison.Ordinal));
    }
}
