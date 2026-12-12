using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The demoted globalconfig copies are exempt from the bypass scan only at the exact path the writer recorded and while their
/// bytes hash to what it recorded (0006 step 2, "findings never stop the build"). The same bytes elsewhere, the same name
/// elsewhere and changed bytes are scanned like any consumer file.
/// </summary>
public sealed class InjectDemotedTrustTests : IDisposable
{
    private const string Lowering = "dotnet_diagnostic.CA1822.severity = none lowers gated rule CA1822";

    private readonly InjectLayout _layout = new();
    private readonly TestRepo _repo = new();

    public InjectDemotedTrustTests() => _repo.Catalog = TestRepo.CatalogOf(("CA1822", "error"));

    public void Dispose()
    {
        _repo.Dispose();
        _layout.Dispose();
    }

    // The verified originals carry a `none` line, so every copy of them is a file the scan would report if it looked at it.
    private (InjectFileWriter.WriteResult Write, InjectPolicy Inject) Prepare(bool recordDemoted = true)
    {
        ResolvedPackage sy11a = _layout.AddSy11aPackage();
        File.WriteAllText(sy11a.BuildTransitiveFiles[2], "is_global = true\nglobal_level = 100\ndotnet_diagnostic.CA1822.severity = none\n");
        File.WriteAllText(sy11a.BuildTransitiveFiles[3], "is_global = true\nglobal_level = 200\ndotnet_diagnostic.CA1822.severity = none\n");
        InjectFileWriter.WriteResult write = InjectFileWriter.Write(_layout.TempRoot, _layout.Resolution, _layout.Workspace);
        Assert.False(write.Failed);
        InjectPolicy inject = _layout.Policy(write.GlobalConfigPath!, write.GlobalConfigHash!);
        if (recordDemoted)
        {
            inject = inject
                .WithDemotedConfig(write.DemotedMainConfigPath!, write.DemotedMainConfigHash!)
                .WithDemotedConfig(write.DemotedTestProjectsConfigPath!, write.DemotedTestProjectsConfigHash!);
        }

        return (write, inject);
    }

    private string VerifiedDirectory => Path.Combine(_layout.Packages[0].PackageDirectory, "buildTransitive");

    private string[] ScanMessages(InjectPolicy inject, params string[] configFiles) =>
        ScanMessages(inject, new Dictionary<string, string>(StringComparer.Ordinal), configFiles);

    private string[] ScanMessages(InjectPolicy inject, IReadOnlyDictionary<string, string> inputFileHashes, params string[] configFiles)
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            Properties = InjectLayout.Project(VerifiedDirectory, InjectLayout.Sy11aVersion).Properties,
            ConfigFiles = configFiles,
            InputFileHashes = inputFileHashes,
        });
        _repo.Inject = inject;
        return [.. _repo.Build().Findings.Where(f => string.Equals(f.RuleId, "SY-SEVERITY", StringComparison.Ordinal)).Select(f => f.Message)];
    }

    private bool IsPackageFile(InjectPolicy inject, string path, IReadOnlyDictionary<string, string>? inputFileHashes = null, ConfigFileSnapshot? snapshot = null)
    {
        CompiledProject project = InjectLayout.Project(VerifiedDirectory, InjectLayout.Sy11aVersion);
        if (inputFileHashes is not null)
        {
            project = project with { InputFileHashes = inputFileHashes };
        }

        return PackageLocation.IsPackageFile(_layout.Trust(), _layout.Repository, selfPolicy: false, project, path, inject, snapshot);
    }

    [Fact]
    public void BothDemotedCopies_AtTheirRecordedPathAndHash_AreNotScanned()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare();

        string[] messages = ScanMessages(inject, write.DemotedMainConfigPath!, write.DemotedTestProjectsConfigPath!);

        Assert.Empty(messages);
    }

    [Fact]
    public void ADemotedCopyWhoseBytesChanged_IsScanned()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare();
        File.AppendAllText(write.DemotedMainConfigPath!, "dotnet_analyzer_diagnostic.severity = none\n");

        string[] messages = ScanMessages(inject, write.DemotedMainConfigPath!, write.DemotedTestProjectsConfigPath!);

        Assert.Equal<string>(
            ["dotnet_analyzer_diagnostic.severity = none lowers every rule it covers", Lowering],
            messages.Order(StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    [Fact]
    public void TheSameBytesAtAnotherPath_AreScanned()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare();
        string copy = Path.Combine(Directory.CreateDirectory(Path.Combine(_layout.Base, "elsewhere")).FullName, "Sy11a.Analyzers.globalconfig");
        File.Copy(write.DemotedMainConfigPath!, copy);

        Assert.Equal<string>([Lowering], ScanMessages(inject, copy), StringComparer.Ordinal);
    }

    [Fact]
    public void TheSameFileNameInsideTheRepository_IsScanned()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare();
        string inRepository = Path.Combine(_layout.Repository, "Sy11a.Analyzers.globalconfig");
        File.Copy(write.DemotedMainConfigPath!, inRepository);

        Assert.Equal<string>([Lowering], ScanMessages(inject, inRepository), StringComparer.Ordinal);
    }

    [Fact]
    public void WithoutARecordedEntry_TheDemotedCopyIsScanned()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare(recordDemoted: false);

        Assert.Equal<string>([Lowering], ScanMessages(inject, write.DemotedMainConfigPath!), StringComparer.Ordinal);
    }

    [Fact]
    public void ARecordedHashThatIsNotTheFilesHash_LeavesTheCopyScanned()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare(recordDemoted: false);
        inject = inject.WithDemotedConfig(write.DemotedMainConfigPath!, new string('0', 64));

        Assert.Equal<string>([Lowering], ScanMessages(inject, write.DemotedMainConfigPath!), StringComparer.Ordinal);
    }

    [Fact]
    public void IsPackageFile_AcceptsADemotedCopyOnlyAtItsRecordedPathAndHash()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare();
        string copy = Path.Combine(Directory.CreateDirectory(Path.Combine(_layout.Base, "elsewhere")).FullName, "Sy11a.Analyzers.globalconfig");
        File.Copy(write.DemotedMainConfigPath!, copy);

        Assert.True(IsPackageFile(inject, write.DemotedMainConfigPath!));
        Assert.True(IsPackageFile(inject, write.DemotedTestProjectsConfigPath!));
        Assert.False(IsPackageFile(inject, copy));
    }

    [Fact]
    public void IsPackageFile_RefusesADemotedCopyWhoseBytesChanged_AndOneThatIsMissing()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare();
        File.WriteAllText(write.DemotedMainConfigPath!, "is_global = true\n");
        File.Delete(write.DemotedTestProjectsConfigPath!);

        Assert.False(IsPackageFile(inject, write.DemotedMainConfigPath!));
        Assert.False(IsPackageFile(inject, write.DemotedTestProjectsConfigPath!));
    }

    // Issue #591: with a scan-time snapshot the snapshot's hash of the copy decides, not the disk.
    [Fact]
    public void IsPackageFile_WithASnapshot_DecidesOnTheSnapshotHash_NotOnTheDisk()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare();
        string main = write.DemotedMainConfigPath!;
        string tests = write.DemotedTestProjectsConfigPath!;
        ConfigFileSnapshot matching = new();
        matching.Add(main, File.ReadAllBytes(main));
        ConfigFileSnapshot tampered = new();
        tampered.Add(main, "is_global = true\n"u8.ToArray());
        tampered.Add(tests, File.ReadAllBytes(tests));

        Assert.True(IsPackageFile(inject, main, snapshot: matching));
        Assert.True(IsPackageFile(inject, main), "control: the disk alone trusts the copy");
        Assert.False(IsPackageFile(inject, main, snapshot: tampered));
        Assert.True(IsPackageFile(inject, tests, snapshot: tampered));
        Assert.False(IsPackageFile(inject, tests, snapshot: matching), "a copy the snapshot does not hold is not trusted");
    }

    [Fact]
    public void IsPackageFile_RefusesADemotedCopy_WhenTheRunRecordedNone()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare(recordDemoted: false);

        Assert.False(IsPackageFile(inject, write.DemotedMainConfigPath!));
    }

    // ---- issue #478: in dotnet mode the compiler must have read the recorded bytes ----

    private static Dictionary<string, string> Hashes(params (string Path, string Hash)[] entries) =>
        entries.ToDictionary(e => e.Path, e => e.Hash, StringComparer.Ordinal);

    [Fact]
    public void IsPackageFile_InDotnetMode_AcceptsADemotedCopyWhoseCompileTimeHashIsTheRecordedOne()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare();
        inject = inject with { RequireCompileTimeHashes = true };
        Dictionary<string, string> hashes = Hashes(
            (write.DemotedMainConfigPath!, write.DemotedMainConfigHash!),
            (write.DemotedTestProjectsConfigPath!, write.DemotedTestProjectsConfigHash!.ToUpperInvariant()));

        Assert.True(IsPackageFile(inject, write.DemotedMainConfigPath!, hashes));
        Assert.True(IsPackageFile(inject, write.DemotedTestProjectsConfigPath!, hashes));
    }

    [Fact]
    public void IsPackageFile_InDotnetMode_RefusesADemotedCopyWithADifferentOrMissingCompileTimeHash()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare();
        inject = inject with { RequireCompileTimeHashes = true };
        Dictionary<string, string> hashes = Hashes((write.DemotedMainConfigPath!, new string('0', 64)));

        Assert.False(IsPackageFile(inject, write.DemotedMainConfigPath!, hashes));
        Assert.False(IsPackageFile(inject, write.DemotedTestProjectsConfigPath!, hashes));
    }

    [Fact]
    public void InDotnetMode_ADemotedCopyWithAMatchingCompileTimeHash_IsNotScanned()
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare();
        inject = inject with { RequireCompileTimeHashes = true };

        string[] messages = ScanMessages(inject, Hashes((write.DemotedMainConfigPath!, write.DemotedMainConfigHash!)), write.DemotedMainConfigPath!);

        Assert.Empty(messages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InDotnetMode_ADemotedCopyWhoseCompileTimeHashDiffersOrIsMissing_IsScanned(bool recordAnEntry)
    {
        (InjectFileWriter.WriteResult write, InjectPolicy inject) = Prepare();
        inject = inject with { RequireCompileTimeHashes = true };
        Dictionary<string, string> hashes = recordAnEntry ? Hashes((write.DemotedMainConfigPath!, "unstable")) : Hashes();

        Assert.Equal<string>([Lowering], ScanMessages(inject, hashes, write.DemotedMainConfigPath!), StringComparer.Ordinal);
    }
}
