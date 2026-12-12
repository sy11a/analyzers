using System.Text;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// SY-GENERATED for the package's per-file <c>generated_code</c> editorconfig (R-038): the recorded file must reach the
/// compiler with exactly the content the lint recomputes from the compile items, and no other <c>generated_code</c> key may.
/// </summary>
public sealed class GeneratedCodeConfigLintTests : IDisposable
{
    private const string Migration = "src/App/20261011120000_AddOrders.cs";
    private const string Plain = "src/App/Orders.cs";

    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private string Config => _repo.GeneratedCodeConfigPath("App");

    private string Source(string relativePath) => _repo.WriteSource(relativePath, "class A { }");

    private string[] AppFiles() => [Source(Migration), Source(Plain)];

    // The healthy project's generated file is written for these compile items at once, so a test edits what the package wrote.
    private void AddApp(params string[] compileFiles)
    {
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            ProjectPath = _repo.FullPath("src/App/App.csproj"),
            CompileFiles = compileFiles,
        });
        _repo.SyncGeneratedCodeConfigs();
    }

    private static string Section(string path, string value) => $"[{path}]\ngenerated_code = {value}\n";

    private void Edit(Func<string, string> change) => File.WriteAllText(Config, change(File.ReadAllText(Config)));

    private Finding Single()
    {
        Finding finding = Assert.Single(_repo.Build().Findings);
        Assert.Equal("SY-GENERATED", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
        return finding;
    }

    private string Altered() => $"the package's generated-code editorconfig {Config} is missing, altered or stale for App";

    [Fact]
    public void FileThatMatchesTheCompileItems_IsNotAFinding()
    {
        AddApp(AppFiles());

        Assert.Empty(_repo.Build().Findings);
        string content = File.ReadAllText(Config);
        Assert.Contains("generated_code = true\n", content, StringComparison.Ordinal);
        Assert.Contains("generated_code = false\n", content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("src/App/20260701104604_Phase5b-ModelEvaluationRecord.cs")]
    [InlineData("src/App/20260701104604_Phase5b-ModelEvaluationRecord.Designer.cs")]
    public void DashedMigrationFileName_IsRecordedAsGeneratedAndIsNotAFinding(string dashed)
    {
        string[] files = [Source(dashed), Source(Plain)];
        AddApp(files);

        Assert.Empty(_repo.Build().Findings);
        Assert.Contains(Section(files[0], "true"), File.ReadAllText(Config), StringComparison.Ordinal);
    }

    [Fact]
    public void DashAsTheFirstNameCharacter_IsNotAMigrationAndIsNotAFinding()
    {
        string[] files = [Source("src/App/20260701104604_-Bad.cs"), Source(Plain)];
        AddApp(files);

        Assert.Empty(_repo.Build().Findings);
        Assert.Contains(Section(files[0], "false"), File.ReadAllText(Config), StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectWithoutCompileItems_NeedsOnlyTheHeader()
    {
        AddApp();

        Assert.Equal("is_global = true\n", File.ReadAllText(Config));
        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void NoRecordedPath_IsAFindingForAProjectThePackageIsAppliedTo()
    {
        _ = _repo.AddScanned("App", "net10.0", p =>
        {
            Dictionary<string, string> properties = new(p.Properties, StringComparer.OrdinalIgnoreCase);
            _ = properties.Remove("Sy11aGeneratedCodeConfigFile");
            return p with { ProjectPath = _repo.FullPath("src/App/App.csproj"), Properties = properties };
        });

        Assert.Equal(
            "App records no Sy11aGeneratedCodeConfigFile path; the package's generated-code editorconfig was not fed to the compiler",
            Single().Message);
    }

    [Fact]
    public void FileMissingFromTheConfigFiles_IsAFinding()
    {
        _repo.LeaveGeneratedCodeConfigOutOfConfigFiles("App");
        AddApp(AppFiles());

        Assert.Equal(
            $"the package's generated-code editorconfig {Config} is not among the config files the build fed to the compiler for App",
            Single().Message);
    }

    [Fact]
    public void FileAbsentOnDisk_IsAFinding()
    {
        AddApp(AppFiles());
        File.Delete(Config);

        Assert.Equal(
            $"the package's generated-code editorconfig {Config} is missing or unreadable for App",
            Single().Message);
    }

    // ---- per #572: the file is read from the trust check's snapshot when the run has one ----

    // The trust check reads every listed config file, the package's main globalconfig included, and IsPackageApplied
    // (#594) decides on it through the snapshot: a snapshot without it makes the package "not applied" (a second finding).
    private ConfigFileSnapshot MainConfigSnapshot()
    {
        ConfigFileSnapshot snapshot = new();
        snapshot.Add(_repo.MainConfigPath, File.ReadAllBytes(_repo.MainConfigPath));
        return snapshot;
    }

    private ConfigFileSnapshot SnapshotOf(string path, string content)
    {
        ConfigFileSnapshot snapshot = MainConfigSnapshot();
        snapshot.Add(path, Encoding.UTF8.GetBytes(content));
        return snapshot;
    }

    [Fact]
    public void AlteredOnDiskButHealthyInTheSnapshot_FollowsTheSnapshot()
    {
        string[] files = AppFiles();
        AddApp(files);
        string healthy = File.ReadAllText(Config);
        Edit(text => text.Replace(Section(files[1], "false"), Section(files[1], "true"), StringComparison.Ordinal));
        _repo.ConfigFiles = SnapshotOf(Config, healthy);

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void HealthyOnDiskButAlteredInTheSnapshot_FollowsTheSnapshot()
    {
        string[] files = AppFiles();
        AddApp(files);
        string altered = File.ReadAllText(Config).Replace(Section(files[1], "false"), Section(files[1], "true"), StringComparison.Ordinal);
        _repo.ConfigFiles = SnapshotOf(Config, altered);

        Assert.Equal(Altered(), Single().Message);
    }

    [Fact]
    public void ReadableOnDiskButNotInTheSnapshot_IsMissingOrUnreadable()
    {
        AddApp(AppFiles());
        _repo.ConfigFiles = MainConfigSnapshot();

        Assert.True(File.Exists(Config));
        Assert.Equal(
            $"the package's generated-code editorconfig {Config} is missing or unreadable for App",
            Single().Message);
    }

    [Fact]
    public void SectionFlippedToTrue_IsAFinding()
    {
        string[] files = AppFiles();
        AddApp(files);
        Edit(text => text.Replace(Section(files[1], "false"), Section(files[1], "true"), StringComparison.Ordinal));

        Assert.Equal(Altered(), Single().Message);
    }

    [Fact]
    public void MigrationSectionFlippedToFalse_IsAFinding()
    {
        string[] files = AppFiles();
        AddApp(files);
        Edit(text => text.Replace(Section(files[0], "true"), Section(files[0], "false"), StringComparison.Ordinal));

        Assert.Equal(Altered(), Single().Message);
    }

    [Fact]
    public void SectionDropped_IsAFinding()
    {
        string[] files = AppFiles();
        AddApp(files);
        Edit(text => text.Replace(Section(files[1], "false"), string.Empty, StringComparison.Ordinal));

        Assert.Equal(Altered(), Single().Message);
    }

    [Fact]
    public void ExtraSection_IsAFinding()
    {
        AddApp(AppFiles());
        File.AppendAllText(Config, Section(_repo.FullPath("src/App/Extra.cs"), "false"));

        Assert.Equal(Altered(), Single().Message);
    }

    [Fact]
    public void FileWithoutTheGlobalHeader_IsAFinding()
    {
        AddApp(AppFiles());
        Edit(text => text.Replace("is_global = true\n", string.Empty, StringComparison.Ordinal));

        Assert.Equal(Altered(), Single().Message);
    }

    [Fact]
    public void FileWithCrLfLineEnds_IsAFinding()
    {
        AddApp(AppFiles());
        Edit(text => text.Replace("\n", "\r\n", StringComparison.Ordinal));

        Assert.Equal(Altered(), Single().Message);
    }

    [Fact]
    public void GlobCharactersInAPath_AreEscapedInTheSectionName()
    {
        AddApp(Source("src/App/a{b}/x,y/Orders.cs"));

        Assert.Empty(_repo.Build().Findings);
        Assert.Contains("a\\{b\\}/x\\,y/Orders.cs]\n", File.ReadAllText(Config), StringComparison.Ordinal);

        Edit(text => text.Replace("\\{", "{", StringComparison.Ordinal));
        Assert.Equal(Altered(), Single().Message);
    }

    [Fact]
    public void ItemUnderTheRecordedPackageRoot_MayBeFalse()
    {
        string package = PackageItem("Shared.cs");
        AddApp([.. AppFiles(), package]);

        Assert.Empty(_repo.Build().Findings);
        Assert.Contains(Section(package, "false"), File.ReadAllText(Config), StringComparison.Ordinal);
    }

    [Fact]
    public void ItemUnderTheRecordedPackageRoot_MayBeAbsent()
    {
        string package = PackageItem("Shared.cs");
        string[] files = AppFiles();
        AddApp([.. files, package]);
        File.WriteAllText(Config, TestRepo.GeneratedCodeConfigContent(files));

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void ItemUnderTheRecordedPackageRoot_WithTrue_IsAFinding()
    {
        // A migration-named file inside a package is not R-038's exception: only the package-less item may be true.
        string package = PackageItem("20261011120000_Shared.cs");
        AddApp([.. AppFiles(), package]);

        Assert.Contains(Section(package, "true"), File.ReadAllText(Config), StringComparison.Ordinal);
        Assert.Equal(Altered(), Single().Message);
    }

    [Fact]
    public void ItemOutsideThePackageRoot_CannotBeAbsent()
    {
        string[] files = AppFiles();
        AddApp(files);
        File.WriteAllText(Config, TestRepo.GeneratedCodeConfigContent(files[..1]));

        Assert.Equal(Altered(), Single().Message);
    }

    [Fact]
    public void ItemUnderTheRecordedObjRoot_HasNoSection_AndOneAppearingAnywayIsAFinding()
    {
        string generated = _repo.WriteSource("src/App/obj/Debug/Generated.cs", "class G { }");
        string[] files = AppFiles();
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            ProjectPath = _repo.FullPath("src/App/App.csproj"),
            CompileFiles = [.. files, generated],
            Properties = new Dictionary<string, string>(p.Properties, StringComparer.OrdinalIgnoreCase)
            {
                ["BaseIntermediateOutputPath"] = _repo.FullPath("src/App/obj") + "/",
            },
        });
        File.WriteAllText(Config, TestRepo.GeneratedCodeConfigContent(files));

        Assert.Empty(_repo.Build().Findings);

        File.WriteAllText(Config, TestRepo.GeneratedCodeConfigContent([.. files, generated]));
        Assert.Equal(Altered(), Single().Message);
    }

    // A project whose recorded root property points at a folder inside the repository, with one compile item in that folder.
    // The config has no section for the item: the task skips an item under an obj/bin root, and a package item may be absent.
    private string AddAppWithRoot(string property, string folder, string fileName)
    {
        string item = _repo.WriteSource($"{folder}/{fileName}", "class H { }");
        string[] files = AppFiles();
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            ProjectPath = _repo.FullPath("src/App/App.csproj"),
            CompileFiles = [.. files, item],
            Properties = new Dictionary<string, string>(p.Properties, StringComparer.OrdinalIgnoreCase)
            {
                [property] = _repo.FullPath(folder) + "/",
            },
        });
        File.WriteAllText(Config, TestRepo.GeneratedCodeConfigContent(files));
        return item;
    }

    [Theory]
    [InlineData("BaseOutputPath", "src/App/out")]
    [InlineData("BaseIntermediateOutputPath", "src/App/intermediate")]
    public async Task TrackedItemUnderARecordedOutputRoot_IsAFindingAsync(string property, string folder)
    {
        string item = AddAppWithRoot(property, folder, "Hidden.cs");
        await _repo.TrackAsync(item);

        Finding finding = Single();

        Assert.Contains(item, finding.Message, StringComparison.Ordinal);
        Assert.Contains(_repo.FullPath(folder), finding.Message, StringComparison.Ordinal);
        Assert.Contains("tracked source under the build's output root", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("BaseOutputPath", "src/App/out")]
    [InlineData("BaseIntermediateOutputPath", "src/App/intermediate")]
    public async Task UntrackedItemUnderARecordedOutputRoot_IsNotAFindingAsync(string property, string folder)
    {
        _ = AddAppWithRoot(property, folder, "Built.cs");
        await _repo.TrackAsync();

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public async Task TrackedItemUnderTheRecordedPackageRoot_CannotBeAbsentAsync()
    {
        string item = AddAppWithRoot("NuGetPackageRoot", "vendor/packages", "Shared.cs");
        await _repo.TrackAsync(item);

        // A package root inside the repository is also an SY-BUILDPROP finding; only SY-GENERATED is under test here.
        Finding finding = Assert.Single(_repo.Build().Findings, f => f.RuleId is "SY-GENERATED");
        Assert.Equal(Altered(), finding.Message);
    }

    [Fact]
    public async Task UntrackedItemUnderTheRecordedPackageRoot_MayBeAbsentAsync()
    {
        _ = AddAppWithRoot("NuGetPackageRoot", "vendor/packages", "Shared.cs");
        await _repo.TrackAsync();

        Assert.DoesNotContain(_repo.Build().Findings, f => f.RuleId is "SY-GENERATED");
    }

    [Fact]
    public void RepositoryEditorConfigWithGeneratedCodeTrue_IsStillAFindingAtItsLine()
    {
        string file = _repo.WriteSource(".editorconfig", "[*.cs]", "generated_code = true");
        string[] files = AppFiles();
        _ = _repo.AddScanned("App", "net10.0", p => p with
        {
            ProjectPath = _repo.FullPath("src/App/App.csproj"),
            CompileFiles = files,
            ConfigFiles = [_repo.MainConfigPath, Config, file],
        });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-GENERATED", finding.RuleId);
        Assert.Equal("generated_code = true hides files from the analyzers", finding.Message);
        Assert.Equal(".editorconfig:2:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void AnotherProjectsGeneratedFile_IsNotExemptForThisProject()
    {
        string[] files = [Source(Migration)];
        AddApp(files);
        _ = _repo.AddScanned("Other", "net10.0", p => p with
        {
            ConfigFiles = [_repo.MainConfigPath, _repo.GeneratedCodeConfigPath("Other"), Config],
        });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-GENERATED", finding.RuleId);
        Assert.Equal("generated_code = true hides files from the analyzers", finding.Message);
        Assert.Contains("App.Sy11aGeneratedCode.globalconfig:3:1", FindingFormat.Where(finding), StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectWithoutThePackage_IsNotChecked()
    {
        _ = _repo.AddBare("App", "net10.0", p => p with
        {
            Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Sy11aSdkDirVersion"] = AuditedSdk.Version },
        });

        Assert.Empty(_repo.Build().Findings);
    }

    [Fact]
    public void PolicyDllMissingFromTheAnalyzers_IsNoPolicy()
    {
        string[] without = [.. _repo.HealthyAnalyzers().Where(a => !a.EndsWith("Sy11a.Analyzers.Policy.dll", StringComparison.Ordinal))];
        _ = _repo.AddScanned("App", "net10.0", p => p with { ProjectPath = _repo.FullPath("src/App/App.csproj"), Analyzers = without });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal("SY-NOPOLICY", finding.RuleId);
        Assert.Equal("Sy11a.Analyzers.Policy.dll is not loaded from a trusted path for App", finding.Message);
        Assert.Equal("src/App/App.csproj:1:1", FindingFormat.Where(finding));
    }

    [Fact]
    public void PolicyDllLoadedFromTheRepository_DoesNotCount()
    {
        string[] fromRepository =
        [
            .. _repo.HealthyAnalyzers().Where(a => !a.EndsWith("Sy11a.Analyzers.Policy.dll", StringComparison.Ordinal)),
            _repo.FullPath("tools/Sy11a.Analyzers.Policy.dll"),
        ];
        _ = _repo.AddScanned("App", "net10.0", p => p with { ProjectPath = _repo.FullPath("src/App/App.csproj"), Analyzers = fromRepository });

        Assert.Equal(
            "Sy11a.Analyzers.Policy.dll is not loaded from a trusted path for App",
            Assert.Single(_repo.Build().Findings).Message);
    }

    // A compile item inside the packages root the project recorded as its NuGetPackageRoot.
    private string PackageItem(string fileName)
    {
        string path = Path.Combine(_repo.PackagesRoot, "other.package", "1.0.0", "contentFiles", fileName);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "class B { }");
        return path;
    }
}
