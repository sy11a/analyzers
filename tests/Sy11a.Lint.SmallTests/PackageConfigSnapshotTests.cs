using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

// Per issue #591: the package globalconfig counts as the package's own file only when the bytes the trust check read
// (the scan-time snapshot) carry the audited hash, never on a later disk read alone. The audited bytes are copies of the
// repository's real package files, laid out in a temp directory twice: as the in-tree self-policy folder of a temp
// repository and as a temp NuGet cache folder. Nothing outside the temp directory is touched.
public sealed class PackageConfigSnapshotTests : IDisposable
{
    private const string MainName = "Sy11a.Analyzers.globalconfig";
    private const string TestProjectsName = "Sy11a.Analyzers.TestProjects.globalconfig";
    private const string Tampered = "is_global = true\ndotnet_analyzer_diagnostic.severity = none\n";

    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-pkgsnap-").FullName;
    private readonly string _repository;
    private readonly string _inTree;
    private readonly string _cache;
    private readonly TrustRoots _trust;

    public PackageConfigSnapshotTests()
    {
        _repository = Directory.CreateDirectory(Path.Combine(_base, "repo")).FullName;
        string source = Path.Combine(RepositoryRoot.Find(), "src", "Sy11a.Analyzers", "buildTransitive");
        _inTree = CopyPackageFiles(source, Path.Combine(_repository, "src", "Sy11a.Analyzers", "buildTransitive"));
        string packages = Directory.CreateDirectory(Path.Combine(_base, "packages")).FullName;
        _cache = CopyPackageFiles(source, Path.Combine(packages, "sy11a.analyzers", AuditedSdk.PackageVersion, "buildTransitive"));
        _trust = new TrustRoots(packages, Directory.CreateDirectory(Path.Combine(_base, "dotnet")).FullName, "10.0.0", _repository);
    }

    public void Dispose() => Directory.Delete(_base, recursive: true);

    private static string CopyPackageFiles(string source, string target)
    {
        _ = Directory.CreateDirectory(target);
        foreach (string name in new[] { MainName, TestProjectsName })
        {
            File.Copy(Path.Combine(source, name), Path.Combine(target, name));
        }

        return target;
    }

    private static CompiledProject Project(string packageDirectory, params string[] configFiles)
    {
        return InjectLayout.Project(packageDirectory, AuditedSdk.PackageVersion) with
        {
            ProjectPath = "/repo/App/App.csproj",
            ConfigFiles = configFiles,
        };
    }

    private static ConfigFileSnapshot SnapshotOf(params (string Path, byte[] Bytes)[] files)
    {
        ConfigFileSnapshot snapshot = new();
        foreach ((string path, byte[] bytes) in files)
        {
            snapshot.Add(path, bytes);
        }

        return snapshot;
    }

    private static (string Path, byte[] Bytes) OnDisk(string path) => (path, File.ReadAllBytes(path));

    private static (string Path, byte[] Bytes) Swapped(string path) => (path, System.Text.Encoding.UTF8.GetBytes(Tampered));

    private bool IsFile(bool selfPolicy, string directory, string path, ConfigFileSnapshot? snapshot) =>
        PackageLocation.IsPackageFile(_trust, _repository, selfPolicy, Project(directory), path, inject: null, snapshot);

    // ---- IsPackageFile, non-inject branch ----

    [Theory]
    [InlineData(true, MainName)]
    [InlineData(true, TestProjectsName)]
    [InlineData(false, MainName)]
    [InlineData(false, TestProjectsName)]
    public void AuditedBytesOnDisk_AndInTheSnapshot_AreAPackageFile(bool selfPolicy, string name)
    {
        string directory = selfPolicy ? _inTree : _cache;
        string path = Path.Combine(directory, name);

        Assert.True(IsFile(selfPolicy, directory, path, SnapshotOf(OnDisk(path))));
    }

    [Theory]
    [InlineData(true, MainName)]
    [InlineData(true, TestProjectsName)]
    [InlineData(false, MainName)]
    [InlineData(false, TestProjectsName)]
    public void AuditedBytesOnDisk_ButTamperedBytesInTheSnapshot_AreNotAPackageFile(bool selfPolicy, string name)
    {
        string directory = selfPolicy ? _inTree : _cache;
        string path = Path.Combine(directory, name);

        Assert.True(IsFile(selfPolicy, directory, path, snapshot: null), "control: the disk alone trusts the file");
        Assert.False(IsFile(selfPolicy, directory, path, SnapshotOf(Swapped(path))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APathTheSnapshotDoesNotHold_IsNotAPackageFile(bool selfPolicy)
    {
        string directory = selfPolicy ? _inTree : _cache;
        string held = Path.Combine(directory, TestProjectsName);
        string missing = Path.Combine(directory, MainName);

        Assert.False(IsFile(selfPolicy, directory, missing, SnapshotOf(OnDisk(held))));
        Assert.False(IsFile(selfPolicy, directory, missing, new ConfigFileSnapshot()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutASnapshot_TheDiskDecides(bool selfPolicy)
    {
        string directory = selfPolicy ? _inTree : _cache;
        string path = Path.Combine(directory, MainName);

        Assert.True(IsFile(selfPolicy, directory, path, snapshot: null));
        File.WriteAllText(path, Tampered);
        Assert.False(IsFile(selfPolicy, directory, path, snapshot: null));
    }

    [Fact]
    public void ASnapshotDoesNotMakeAnOtherFileOfThePackageDirectoryAPackageFile()
    {
        string other = Path.Combine(_cache, "Other.globalconfig");
        File.WriteAllText(other, Tampered);

        Assert.False(IsFile(selfPolicy: false, _cache, other, SnapshotOf(OnDisk(other))));
    }

    // ---- PackageConfigSnapshotCheck.Verify ----

    private ToolProblem? Verify(string directory, bool selfPolicy, ConfigFileSnapshot snapshot, params string[] configFiles) =>
        PackageConfigSnapshotCheck.Verify([Project(directory, configFiles)], _trust, _repository, selfPolicy, inject: null, snapshot);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Verify_DiskAudited_SnapshotTampered_IsATrustProblemNamingThePath(bool selfPolicy)
    {
        string directory = selfPolicy ? _inTree : _cache;
        string path = Path.Combine(directory, MainName);

        ToolProblem? problem = Verify(directory, selfPolicy, SnapshotOf(Swapped(path)), path);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Equal(
            $"package config files do not match the audited package: '{path}' for /repo/App/App.csproj (net10.0): the bytes the trust check read are not the audited package file",
            problem.Message);
    }

    // #1283 minor 4: the project path and target framework are written out once in the SY-TRUST message; 4514f939 quoted
    // them raw.
    [Fact]
    public void Verify_AHostileProjectPathAndTargetFramework_AreNeutralisedOnce()
    {
        string path = Path.Combine(_cache, MainName);
        CompiledProject project = Project(_cache, path) with { ProjectPath = "/repo/A" + HostileSpelling.Marks + "/App.csproj", TargetFramework = HostileSpelling.Framework };

        ToolProblem? problem = PackageConfigSnapshotCheck.Verify([project], _trust, _repository, selfPolicy: false, inject: null, SnapshotOf(Swapped(path)));

        Assert.NotNull(problem);
        Assert.Equal(
            $"package config files do not match the audited package: '{path}' for /repo/A{HostileSpelling.MarksShown}/App.csproj ({HostileSpelling.FrameworkShown}): the bytes the trust check read are not the audited package file",
            problem.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Verify_SnapshotAudited_IsClean(bool selfPolicy)
    {
        string directory = selfPolicy ? _inTree : _cache;
        string main = Path.Combine(directory, MainName);
        string tests = Path.Combine(directory, TestProjectsName);

        Assert.Null(Verify(directory, selfPolicy, SnapshotOf(OnDisk(main), OnDisk(tests)), main, tests));
    }

    [Fact]
    public void Verify_APathMissingFromTheSnapshot_IsSkipped()
    {
        string path = Path.Combine(_cache, MainName);

        Assert.Null(Verify(_cache, selfPolicy: false, new ConfigFileSnapshot(), path));
    }

    [Fact]
    public void Verify_ConsumerEditorConfigFiles_AreClean()
    {
        string editorConfig = Path.Combine(_repository, ".editorconfig");
        File.WriteAllText(editorConfig, "root = true\n");
        string path = Path.Combine(_cache, MainName);

        Assert.Null(Verify(_cache, selfPolicy: false, SnapshotOf(OnDisk(editorConfig), OnDisk(path)), editorConfig, path));
    }

    [Fact]
    public void Verify_NamesOnlyTheTamperedFile_OfSeveral()
    {
        string main = Path.Combine(_cache, MainName);
        string tests = Path.Combine(_cache, TestProjectsName);

        ToolProblem? problem = Verify(_cache, selfPolicy: false, SnapshotOf(Swapped(main), OnDisk(tests)), main, tests);

        Assert.NotNull(problem);
        Assert.Contains(main, problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(tests, problem.Message, StringComparison.Ordinal);
    }
}
