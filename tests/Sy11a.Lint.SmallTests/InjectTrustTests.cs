using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Profile-mode trust (0006 R-023): only the verified policy copies of this run count as the package, and only while their
/// bytes are what the snapshot took right after the writer ran. The same layout anywhere else, and any file the build added,
/// swapped or removed under the run's policy directory, stays untrusted.
/// </summary>
public sealed class InjectTrustTests : IDisposable
{
    private const string Cfg = "sy11a.inject.globalconfig";
    private const string NotThePinnedVersion = "3.0.291";

    private readonly InjectLayout _layout = new();
    private readonly ResolvedPackage _sy11a;
    private readonly ResolvedPackage _other;

    public InjectTrustTests()
    {
        _sy11a = _layout.AddSy11aPackage();
        _other = _layout.AddPackage("meziantou.analyzer", NotThePinnedVersion, ["analyzers/dotnet/cs/Meziantou.Analyzer.dll"], ["buildTransitive/Meziantou.props"]);
    }

    public void Dispose() => _layout.Dispose();

    private string MainConfig => _sy11a.BuildTransitiveFiles[2];

    private static string BuildTransitive(ResolvedPackage package) => Path.Combine(package.PackageDirectory, "buildTransitive");

    private InjectPolicy Snapshot() => _layout.Policy(Path.Combine(_layout.TempRoot, Cfg), "unused");

    private bool IsDir(InjectPolicy? inject, string directory, string? recordedVersion = InjectLayout.Sy11aVersion) =>
        PackageLocation.IsTrustedPackageDir(_layout.Trust(), _layout.Repository, selfPolicy: false, InjectLayout.Project(directory, recordedVersion), directory, inject);

    private bool IsFile(InjectPolicy? inject, string path, string? directory = null, string? recordedVersion = InjectLayout.Sy11aVersion) =>
        PackageLocation.IsPackageFile(_layout.Trust(), _layout.Repository, selfPolicy: false, InjectLayout.Project(directory ?? BuildTransitive(_sy11a), recordedVersion), path, inject);

    private bool IsAnalyzer(InjectPolicy? inject, string path, TrustRoots? trust = null) =>
        PackageLocation.IsTrustedAnalyzerPath(trust ?? _layout.Trust(), path, InjectLayout.Project(BuildTransitive(_sy11a), InjectLayout.Sy11aVersion), inject);

    // Moves the sy11a.analyzers package behind a symbolic link that leaves the run's directory.
    private ResolvedPackage LinkedPackageOutsideTheRun()
    {
        string outside = Path.Combine(_layout.Base, "outside");
        ResolvedPackage real = InjectLayout.Lay(outside, InjectLayout.Sy11aId, InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, InjectLayout.Sy11aBuildTransitive);
        string linkRoot = Path.Combine(_layout.Base, "run-with-link", "policy");
        _ = Directory.CreateDirectory(linkRoot);
        _ = Directory.CreateSymbolicLink(Path.Combine(linkRoot, InjectLayout.Sy11aId), Path.Combine(outside, InjectLayout.Sy11aId));
        string Through(string path) => path.Replace(outside, linkRoot, StringComparison.Ordinal);
        return real with
        {
            PackageDirectory = Through(real.PackageDirectory),
            BuildTransitiveFiles = [.. real.BuildTransitiveFiles.Select(p => Through(p))],
            AnalyzerDlls = [.. real.AnalyzerDlls.Select(p => Through(p))],
        };
    }

    // <Base>/a and <Base>/b link to each other; the returned path is a directory spelled through the cycle.
    private string PathThroughALinkCycle(string leaf) => Path.Combine(LinkCycle.In(_layout.Base), leaf);

    private void AssertNothingTrusted(InjectPolicy inject)
    {
        Assert.False(IsDir(inject, BuildTransitive(_sy11a)));
        Assert.False(IsFile(inject, MainConfig));
        Assert.False(IsAnalyzer(inject, _sy11a.AnalyzerDlls[0]));
    }

    // ---- the package directory ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheVerifiedBuildTransitiveFolder_IsTrusted_WithOrWithoutATrailingSeparator(bool trailingSeparator)
    {
        string directory = BuildTransitive(_sy11a) + (trailingSeparator ? "/" : string.Empty);

        Assert.True(IsDir(Snapshot(), directory));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("9.9.9", false)]
    [InlineData("1.2.3", true)]
    [InlineData("1.2.3-other", false)]
    public void TheRecordedVersion_MustEqualTheResolvedVersion(string? recorded, bool trusted) =>
        Assert.Equal(trusted, IsDir(Snapshot(), BuildTransitive(_sy11a), recorded));

    [Fact]
    public void WithoutAnInjectPolicy_TheSameFolderIsNotTrusted() =>
        Assert.False(IsDir(inject: null, BuildTransitive(_sy11a)));

    [Fact]
    public void ASubdirectoryOfBuildTransitive_AndEveryOtherFolderOfTheRun_AreNotThePackageDirectory()
    {
        string sub = Path.Combine(BuildTransitive(_sy11a), "sub");
        _ = Directory.CreateDirectory(sub);
        string[] directories =
        [
            sub,
            _sy11a.PackageDirectory,
            Path.Combine(_sy11a.PackageDirectory, "analyzers"),
            Path.GetDirectoryName(_sy11a.PackageDirectory)!,
            _layout.PolicyRoot,
            _layout.TempRoot,
            BuildTransitive(_other),
            _other.PackageDirectory,
        ];
        InjectPolicy inject = Snapshot();

        Assert.All(directories, directory => Assert.False(IsDir(inject, directory), directory));
        Assert.True(IsDir(inject, BuildTransitive(_sy11a)), "control: the package's own buildTransitive folder is trusted");
    }

    [Fact]
    public void TheSameLayoutElsewhere_IsNotTrusted()
    {
        ResolvedPackage copy = InjectLayout.Lay(Path.Combine(_layout.Base, "elsewhere"), InjectLayout.Sy11aId, InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, InjectLayout.Sy11aBuildTransitive);
        InjectPolicy inject = Snapshot();

        Assert.False(IsDir(inject, BuildTransitive(copy)));
        Assert.False(IsFile(inject, copy.BuildTransitiveFiles[2], BuildTransitive(copy)));
        Assert.False(IsAnalyzer(inject, copy.AnalyzerDlls[0]));
        Assert.True(IsDir(inject, BuildTransitive(_sy11a)), "control: the run's own copy is trusted");
    }

    [Fact]
    public void TheSameLayoutInsideTheRepository_IsNotTrusted_EvenWhenTheRunListsIt()
    {
        ResolvedPackage inRepository = InjectLayout.Lay(Path.Combine(_layout.Repository, "policy"), InjectLayout.Sy11aId, InjectLayout.Sy11aVersion, InjectLayout.Sy11aAnalyzerDlls, InjectLayout.Sy11aBuildTransitive);
        string config = Path.Combine(_layout.TempRoot, Cfg);

        InjectPolicy listed = _layout.Policy(config, "unused", [inRepository]);
        InjectPolicy repositoryAsRunRoot = _layout.Policy(config, "unused", [inRepository], tempRoot: _layout.Repository);

        foreach (InjectPolicy inject in new[] { listed, repositoryAsRunRoot })
        {
            Assert.False(IsDir(inject, BuildTransitive(inRepository)));
            Assert.False(IsFile(inject, inRepository.BuildTransitiveFiles[2], BuildTransitive(inRepository)));
            Assert.False(IsAnalyzer(inject, inRepository.AnalyzerDlls[0]));
        }
    }

    [Fact]
    public void APackageDirectoryOutsideTheRunsTempRoot_IsNotTrusted_EvenWhenTheRunListsIt()
    {
        InjectPolicy elsewhereRoot = _layout.Policy(Path.Combine(_layout.TempRoot, Cfg), "unused", tempRoot: Directory.CreateDirectory(Path.Combine(_layout.Base, "other-run")).FullName);

        AssertNothingTrusted(elsewhereRoot);
    }

    [Fact]
    public void AFolderUnderTheRunsPolicyRootThatResolveDidNotReturn_IsNotTrusted()
    {
        ResolvedPackage rogue = InjectLayout.Lay(_layout.PolicyRoot, InjectLayout.Sy11aId, "9.9.9", InjectLayout.Sy11aAnalyzerDlls, InjectLayout.Sy11aBuildTransitive);
        InjectPolicy inject = Snapshot();

        Assert.False(IsDir(inject, BuildTransitive(rogue), "9.9.9"));
        Assert.False(IsDir(inject, BuildTransitive(rogue)));
        Assert.False(IsFile(inject, rogue.BuildTransitiveFiles[2], BuildTransitive(rogue), "9.9.9"));
        Assert.False(IsAnalyzer(inject, rogue.AnalyzerDlls[0]));
    }

    [Fact]
    public void ARunWithoutPackages_TrustsNothing()
    {
        InjectPolicy empty = _layout.Policy(Path.Combine(_layout.TempRoot, Cfg), "unused", []);

        Assert.False(IsDir(empty, BuildTransitive(_sy11a)));
        Assert.False(IsFile(empty, MainConfig));
        Assert.False(IsAnalyzer(empty, _sy11a.AnalyzerDlls[0]));
    }

    [Fact]
    public void APackageBehindASymbolicLinkThatLeavesTheRunsTempRoot_IsNotTrusted()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a symlink needs a privilege on Windows");
        ResolvedPackage linked = LinkedPackageOutsideTheRun();
        InjectPolicy inject = _layout.Policy(Path.Combine(_layout.TempRoot, Cfg), "unused", [linked], tempRoot: Path.Combine(_layout.Base, "run-with-link"));

        Assert.False(IsDir(inject, BuildTransitive(linked)));
        Assert.False(IsFile(inject, linked.BuildTransitiveFiles[2], BuildTransitive(linked)));
        Assert.False(IsAnalyzer(inject, linked.AnalyzerDlls[0]));
    }

    // ---- the package's files (a verified entry, re-hashed at scan time) ----

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void EachVerifiedBuildTransitiveFile_IsAPackageFile(int index) =>
        Assert.True(IsFile(Snapshot(), _sy11a.BuildTransitiveFiles[index]));

    [Fact]
    public void AVerifiedFileWhoseBytesChangedAfterTheSnapshot_IsNotAPackageFile()
    {
        InjectPolicy inject = Snapshot();
        File.WriteAllText(MainConfig, "is_global = true\ndotnet_analyzer_diagnostic.severity = none\n");

        Assert.False(IsFile(inject, MainConfig));
    }

    [Fact]
    public void AVerifiedFileThatIsMissingAtScanTime_IsNotAPackageFile()
    {
        InjectPolicy inject = Snapshot();
        File.Delete(MainConfig);

        Assert.False(IsFile(inject, MainConfig));
    }

    [Fact]
    public void ANewFileNextToTheVerifiedOnes_IsNotAPackageFile()
    {
        InjectPolicy inject = Snapshot();
        string added = Path.Combine(BuildTransitive(_sy11a), "Added.globalconfig");
        File.WriteAllText(added, "is_global = true\n");

        Assert.False(IsFile(inject, added));
        Assert.True(IsFile(inject, MainConfig), "control: the verified file next to it is still trusted");
    }

    [Fact]
    public void AFileInASubdirectoryOfBuildTransitive_IsNotAPackageFile_EvenWithTheSubdirectoryAsThePackageDirectory()
    {
        InjectPolicy inject = Snapshot();
        string sub = Path.Combine(BuildTransitive(_sy11a), "sub");
        _ = Directory.CreateDirectory(sub);
        string file = Path.Combine(sub, "Sy11a.Analyzers.globalconfig");
        File.WriteAllText(file, File.ReadAllText(MainConfig));

        Assert.False(IsFile(inject, file, sub));
        Assert.False(IsFile(inject, file));
    }

    [Fact]
    public void ANonSy11aPackagesFile_IsNotAPackageFile_EvenWithItsOwnFolderAsThePackageDirectory()
    {
        InjectPolicy inject = Snapshot();

        Assert.False(IsFile(inject, _other.BuildTransitiveFiles[0], BuildTransitive(_other)));
        Assert.False(IsFile(inject, _other.BuildTransitiveFiles[0]));
    }

    [Fact]
    public void APathWithADotDotSegment_IsNotAPackageFile()
    {
        string path = Path.Combine(BuildTransitive(_sy11a), "..", "buildTransitive", "Sy11a.Analyzers.globalconfig");

        Assert.False(IsFile(Snapshot(), path));
    }

    [Fact]
    public void TheVerifiedMainConfig_MakesThePackageApplied()
    {
        CompiledProject project = InjectLayout.Project(BuildTransitive(_sy11a), InjectLayout.Sy11aVersion) with { ConfigFiles = [MainConfig] };

        Assert.True(PackageLocation.IsPackageApplied(_layout.Trust(), _layout.Repository, selfPolicy: false, project, Snapshot()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("9.9.9")]
    public void ARecordedVersionThatDiffersFromTheResolvedOne_FailsClosed(string? recorded)
    {
        CompiledProject project = InjectLayout.Project(BuildTransitive(_sy11a), recorded) with { ConfigFiles = [MainConfig] };

        Assert.False(PackageLocation.IsPackageApplied(_layout.Trust(), _layout.Repository, selfPolicy: false, project, Snapshot()));
    }

    // ---- issue #591: with a scan-time snapshot, the snapshot's hash decides, not the disk ----

    private bool IsFileBySnapshot(InjectPolicy inject, string path, ConfigFileSnapshot snapshot) =>
        PackageLocation.IsPackageFile(_layout.Trust(), _layout.Repository, selfPolicy: false, InjectLayout.Project(BuildTransitive(_sy11a), InjectLayout.Sy11aVersion), path, inject, snapshot);

    private static ConfigFileSnapshot SnapshotWith(string path, byte[] bytes)
    {
        ConfigFileSnapshot snapshot = new();
        snapshot.Add(path, bytes);
        return snapshot;
    }

    [Fact]
    public void ASnapshotHashThatMatchesTheRecordedOne_IsAPackageFile()
    {
        InjectPolicy inject = Snapshot();

        Assert.True(IsFileBySnapshot(inject, MainConfig, SnapshotWith(MainConfig, File.ReadAllBytes(MainConfig))));
    }

    [Fact]
    public void ASnapshotHashThatDiffersFromTheRecordedOne_IsNotAPackageFile_WhileTheDiskStillMatches()
    {
        InjectPolicy inject = Snapshot();
        ConfigFileSnapshot tampered = SnapshotWith(MainConfig, "is_global = true\ndotnet_analyzer_diagnostic.severity = none\n"u8.ToArray());

        Assert.True(IsFile(inject, MainConfig), "control: the disk matches the recorded hash");
        Assert.False(IsFileBySnapshot(inject, MainConfig, tampered));
    }

    [Fact]
    public void AVerifiedFileThatTheSnapshotDoesNotHold_IsNotAPackageFile()
    {
        InjectPolicy inject = Snapshot();
        string other = _sy11a.BuildTransitiveFiles[3];

        Assert.False(IsFileBySnapshot(inject, MainConfig, SnapshotWith(other, File.ReadAllBytes(other))));
        Assert.False(IsFileBySnapshot(inject, MainConfig, new ConfigFileSnapshot()));
    }

    // #594: IsPackageApplied decides on the snapshot too, so "applied" agrees with the file-by-file scan.
    private bool IsAppliedBySnapshot(InjectPolicy inject, ConfigFileSnapshot snapshot)
    {
        CompiledProject project = InjectLayout.Project(BuildTransitive(_sy11a), InjectLayout.Sy11aVersion) with { ConfigFiles = [MainConfig] };
        return PackageLocation.IsPackageApplied(_layout.Trust(), _layout.Repository, selfPolicy: false, project, inject, snapshot);
    }

    [Fact]
    public void ASnapshotHashThatMatchesTheRecordedOne_MakesThePackageApplied() =>
        Assert.True(IsAppliedBySnapshot(Snapshot(), SnapshotWith(MainConfig, File.ReadAllBytes(MainConfig))));

    [Fact]
    public void ASnapshotHashThatDiffersFromTheRecordedOne_DoesNotApplyThePackage_WhileTheDiskStillMatches()
    {
        InjectPolicy inject = Snapshot();
        ConfigFileSnapshot tampered = SnapshotWith(MainConfig, "is_global = true\ndotnet_analyzer_diagnostic.severity = none\n"u8.ToArray());

        Assert.True(IsFile(inject, MainConfig), "control: the disk matches the recorded hash");
        Assert.False(IsAppliedBySnapshot(inject, tampered));
    }

    // ---- issue #478: in dotnet mode the compiler must have read the verified bytes ----

    private CompiledProject MainConfigProject(params (string Path, string Hash)[] compileTimeHashes)
    {
        CompiledProject project = InjectLayout.Project(BuildTransitive(_sy11a), InjectLayout.Sy11aVersion);
        return project with
        {
            ConfigFiles = [MainConfig],
            InputFileHashes = compileTimeHashes.ToDictionary(h => h.Path, h => h.Hash, StringComparer.Ordinal),
        };
    }

    private static string RecordedHash(InjectPolicy inject, string path) => inject.VerifiedFiles[ResolvedPath.Of(path)];

    [Fact]
    public void InDotnetMode_TheVerifiedMainConfigWithAMatchingCompileTimeHash_MakesThePackageApplied()
    {
        InjectPolicy inject = Snapshot() with { RequireCompileTimeHashes = true };
        CompiledProject project = MainConfigProject((MainConfig, RecordedHash(inject, MainConfig).ToUpperInvariant()));

        Assert.True(PackageLocation.IsPackageFile(_layout.Trust(), _layout.Repository, selfPolicy: false, project, MainConfig, inject));
        Assert.True(PackageLocation.IsPackageApplied(_layout.Trust(), _layout.Repository, selfPolicy: false, project, inject));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InDotnetMode_TheVerifiedMainConfigWithADifferentOrMissingCompileTimeHash_DoesNotApplyThePackage(bool recordAnEntry)
    {
        InjectPolicy inject = Snapshot() with { RequireCompileTimeHashes = true };
        CompiledProject project = recordAnEntry ? MainConfigProject((MainConfig, new string('0', 64))) : MainConfigProject();

        Assert.False(PackageLocation.IsPackageFile(_layout.Trust(), _layout.Repository, selfPolicy: false, project, MainConfig, inject));
        Assert.False(PackageLocation.IsPackageApplied(_layout.Trust(), _layout.Repository, selfPolicy: false, project, inject));
    }

    [Fact]
    public void InMsBuildMode_TheVerifiedMainConfigAppliesThePackage_WithoutAnyCompileTimeHash() =>
        Assert.True(PackageLocation.IsPackageApplied(_layout.Trust(), _layout.Repository, selfPolicy: false, MainConfigProject((MainConfig, new string('0', 64))), Snapshot()));

    // ---- the analyzer dlls ----

    [Fact]
    public void EveryVerifiedAnalyzerDll_IsTrusted()
    {
        InjectPolicy inject = Snapshot();
        string[] dlls = [.. _sy11a.AnalyzerDlls, .. _other.AnalyzerDlls];

        Assert.All(dlls, dll => Assert.True(IsAnalyzer(inject, dll), dll));
    }

    [Fact]
    public void AVerifiedAnalyzerDll_IsTrustedWhenTheTrustRootsAreInvalidToo()
    {
        TrustRoots invalid = new(string.Empty, string.Empty, sdkVersion: null, _layout.Repository);

        Assert.True(IsAnalyzer(Snapshot(), _sy11a.AnalyzerDlls[0], invalid));
        Assert.False(IsAnalyzer(inject: null, _sy11a.AnalyzerDlls[0], invalid));
    }

    [Fact]
    public void ANewDllNextToAVerifiedOne_IsNotTrusted()
    {
        InjectPolicy inject = Snapshot();
        string added = Path.Combine(Path.GetDirectoryName(_sy11a.AnalyzerDlls[0])!, "Added.dll");
        File.WriteAllText(added, "dll added by the build");

        Assert.False(IsAnalyzer(inject, added));
        Assert.True(IsAnalyzer(inject, _sy11a.AnalyzerDlls[0]), "control: the verified dll is still trusted");
    }

    [Fact]
    public void AVerifiedDllWhoseBytesChanged_IsNotTrusted()
    {
        InjectPolicy inject = Snapshot();
        File.WriteAllText(_sy11a.AnalyzerDlls[1], "a permissive copy");

        Assert.False(IsAnalyzer(inject, _sy11a.AnalyzerDlls[1]));
        Assert.True(IsAnalyzer(inject, _sy11a.AnalyzerDlls[0]), "control: the unchanged dll is still trusted");
    }

    [Fact]
    public void AVerifiedDllThatIsMissing_IsNotTrusted()
    {
        InjectPolicy inject = Snapshot();
        File.Delete(_sy11a.AnalyzerDlls[0]);

        Assert.False(IsAnalyzer(inject, _sy11a.AnalyzerDlls[0]));
    }

    [Fact]
    public void ABytesChangeBetweenTwoScans_IsSeenOnceTheHashCacheIsReset()
    {
        InjectPolicy inject = Snapshot();
        Assert.True(IsAnalyzer(inject, _sy11a.AnalyzerDlls[0]));
        File.WriteAllText(_sy11a.AnalyzerDlls[0], "swapped between the two builds");

        inject.ResetObservedHashCache();

        Assert.False(IsAnalyzer(inject, _sy11a.AnalyzerDlls[0]));
    }

    [Fact]
    public void ADllOfAPackageBehindAnEscapingSymbolicLink_IsNotTrusted()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a symlink needs a privilege on Windows");
        ResolvedPackage linked = LinkedPackageOutsideTheRun();
        InjectPolicy inject = _layout.Policy(Path.Combine(_layout.TempRoot, Cfg), "unused", [linked], tempRoot: Path.Combine(_layout.Base, "run-with-link"));

        Assert.False(IsAnalyzer(inject, linked.AnalyzerDlls[0]));
    }

    // ---- the signature cache the snapshot pre-marks ----

    // The analyzers the snapshot verified, as the pre-trusted map the signature cache reads (path -> verified hash).
    private static Dictionary<string, string> PreTrusted(InjectPolicy inject)
        => inject.VerifiedAnalyzerPaths.ToDictionary(path => path, path => inject.VerifiedFiles[path], StringComparer.Ordinal);

    [Fact]
    public async Task SignatureCache_TrustsAVerifiedDllAndNotANewOneAsync()
    {
        InjectPolicy inject = Snapshot();
        string added = Path.Combine(Path.GetDirectoryName(_sy11a.AnalyzerDlls[0])!, "Added.dll");
        await File.WriteAllTextAsync(added, "dll added by the build", TestContext.Current.CancellationToken);

        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(
            _layout.Trust(), string.Empty, [], PreTrusted(inject), TestContext.Current.CancellationToken);

        Assert.True(cache.IsTrustedAnalyzer(_sy11a.AnalyzerDlls[0]));
        Assert.False(cache.IsTrustedAnalyzer(added));
    }

    [Fact]
    public async Task SignatureCache_RefusesAVerifiedDllWhoseBytesChangedAsync()
    {
        InjectPolicy inject = Snapshot();
        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(
            _layout.Trust(), string.Empty, [], PreTrusted(inject), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(_sy11a.AnalyzerDlls[1], "a permissive copy", TestContext.Current.CancellationToken);

        Assert.False(cache.IsTrustedAnalyzer(_sy11a.AnalyzerDlls[1]));
        Assert.True(cache.IsTrustedAnalyzer(_sy11a.AnalyzerDlls[0]));
    }

    [Fact]
    public async Task SignatureCache_RefusesAVerifiedDllThatIsMissingAsync()
    {
        InjectPolicy inject = Snapshot();
        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(
            _layout.Trust(), string.Empty, [], PreTrusted(inject), TestContext.Current.CancellationToken);
        File.Delete(_sy11a.AnalyzerDlls[0]);

        Assert.False(cache.IsTrustedAnalyzer(_sy11a.AnalyzerDlls[0]));
    }

    // The temp root is the one place every inject trust is anchored to: when it cannot be resolved, nothing of the run is trusted.
    [Fact]
    public void AnInjectPolicyWhoseTempRootIsALinkCycle_TrustsNothingOfTheRun()
    {
        InjectPolicy cyclic = _layout.Policy(Path.Combine(_layout.TempRoot, Cfg), "unused", tempRoot: PathThroughALinkCycle("run"));
        InjectPolicy sound = Snapshot();

        Assert.Null(cyclic.RealTempRoot);
        Assert.True(IsDir(sound, BuildTransitive(_sy11a)), "control: the same run with a resolvable temp root is trusted");
        Assert.True(IsAnalyzer(sound, _sy11a.AnalyzerDlls[0]), "control: the same run with a resolvable temp root is trusted");
        AssertNothingTrusted(cyclic);
    }

    [Fact]
    public void ThePackageDirectorySpelledThroughALinkCycle_IsNotTrusted()
    {
        string cyclicRun = PathThroughALinkCycle("run");
        string cyclic = Path.Combine(cyclicRun, "policy", InjectLayout.Sy11aId, InjectLayout.Sy11aVersion, "buildTransitive");
        InjectPolicy sameCycle = _layout.Policy(Path.Combine(_layout.TempRoot, Cfg), "unused", tempRoot: cyclicRun);

        Assert.False(IsDir(sameCycle, cyclic), "the temp root and the folder are spelled through the same cycle");
        Assert.False(IsDir(Snapshot(), cyclic));
        Assert.True(IsDir(Snapshot(), BuildTransitive(_sy11a)), "control: the real folder is trusted");
    }

    [Fact]
    public void TheSnapshot_OmitsAFileSpelledThroughALinkCycle()
    {
        string cyclic = Path.Combine(PathThroughALinkCycle("run"), "policy", "Sy11a.Analyzers.Policy.dll");
        ResolvedPackage package = _sy11a with { AnalyzerDlls = [cyclic], BuildTransitiveFiles = [] };

        (IReadOnlyDictionary<string, string> files, IReadOnlySet<string> analyzers, IReadOnlySet<string> buildTransitive) = InjectPolicy.Snapshot([package]);

        Assert.Empty(files);
        Assert.Empty(analyzers);
        Assert.Empty(buildTransitive);
    }
}
