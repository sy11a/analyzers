using System.Text;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The obj/bin filter's blind spot (R-038) as <see cref="RepositoryChecks.ScanAll"/> reports it: a compile item under the
/// recorded $(BaseIntermediateOutputPath) or $(BaseOutputPath) that git tracks is hidden source, SY-GENERATED at the
/// project file naming the item and the root. An untracked item there, an item under no recorded root and a build
/// that recorded no root stay quiet. The project applies the package from a packages root outside the temporary
/// repository (the package's real globalconfigs, hash-equal to the embedded ones), and its generated-code editorconfig
/// holds exactly the content the package's inline task writes, so the recorded-root check is the only one left to
/// decide; the tracked set is git's output parsed in memory, no git runs.
/// </summary>
public sealed class RepositoryChecksTrackedOutputRootTests : IDisposable
{
    private const string MainConfigName = "Sy11a.Analyzers.globalconfig";
    private const string TestProjectsConfigName = "Sy11a.Analyzers.TestProjects.globalconfig";

    private readonly TempDirectory _temp = new();
    private readonly string _repo;
    private readonly string _packagesRoot;
    private readonly string _packageDir;
    private readonly string _generatedConfig;

    public RepositoryChecksTrackedOutputRootTests()
    {
        _repo = _temp.Combine("repo");
        _ = Directory.CreateDirectory(_repo);
        _packagesRoot = _temp.Combine("outside", "packages");
        _packageDir = Path.Combine(_packagesRoot, "sy11a.analyzers", AuditedSdk.PackageVersion, "buildTransitive");
        _ = Directory.CreateDirectory(_packageDir);
        _ = Directory.CreateDirectory(_temp.Combine("outside", "dotnet"));
        string source = Path.Combine(RepositoryRoot.Find(), "src", "Sy11a.Analyzers", "buildTransitive");
        foreach (string name in new[] { MainConfigName, TestProjectsConfigName })
        {
            File.Copy(Path.Combine(source, name), Path.Combine(_packageDir, name));
        }

        _generatedConfig = _temp.Combine("outside", "obj", "App.Sy11aGeneratedCode.globalconfig");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(_generatedConfig)!);
        File.WriteAllText(Path.Combine(_repo, "global.json"), $$"""{ "sdk": { "version": "{{AuditedSdk.Version}}" } }""");
    }

    public void Dispose() => _temp.Dispose();

    private string InRepo(string relative) => Path.Combine(_repo, relative.Replace('/', Path.DirectorySeparatorChar));

    // The root the finding names: the recorded root's full path with a trailing separator.
    private string Root(string relative) => InRepo(relative) + Path.DirectorySeparatorChar;

    private string Expected(string item, string root) =>
        $"{InRepo(item)} is tracked source under the build's output root {Root(root)}; it would escape analysis (R-038)";

    // The section name the task writes for an item: its full path, '/' separated on Windows; the temporary paths hold
    // no glob metacharacter to escape.
    private static string SectionName(string fullPath) =>
        OperatingSystem.IsWindows() ? fullPath.Replace('\\', '/') : fullPath;

    // The SY-GENERATED findings of an applied project with these compile items (repository-relative) and recorded
    // roots; `sections` are the items the generated-code editorconfig holds a section for (the task skips an item under
    // a recorded root), and `tracked` is git's tracked list.
    private List<(string Message, string Path, int Line, int Column)> Scan(
        string[] compileFiles, string[] sections, string[] tracked, string? obj = null, string? bin = null, bool gitAvailable = true)
    {
        StringBuilder content = new("is_global = true\n");
        foreach (string item in sections)
        {
            _ = content.Append('[').Append(SectionName(InRepo(item))).Append("]\ngenerated_code = false\n");
        }

        File.WriteAllText(_generatedConfig, content.ToString());

        Dictionary<string, string> properties = new(StringComparer.OrdinalIgnoreCase)
        {
            [PackageLocation.Properties.Version] = AuditedSdk.PackageVersion,
            [PackageLocation.Properties.PackageDir] = _packageDir,
            [PackageLocation.Properties.GeneratedCodeConfigFile] = _generatedConfig,
        };
        if (obj is not null)
        {
            properties[PackageLocation.Properties.BaseIntermediateOutputPath] = obj.Trim().Length is 0 ? obj : InRepo(obj);
        }

        if (bin is not null)
        {
            properties[PackageLocation.Properties.BaseOutputPath] = InRepo(bin);
        }

        CompiledProject project = new("App", "net10.0", "app.sarif", InRepo("src/App/App.csproj"))
        {
            Properties = properties,
            ConfigFiles = [Path.Combine(_packageDir, MainConfigName), _generatedConfig],
            PackageReferences = ["Sy11a.Analyzers"],
            CompileFiles = [.. compileFiles.Select(f => InRepo(f))],
        };
        TrackedFiles trackedFiles = gitAvailable
            ? TrackedFiles.FromGitOutput(string.Join('\0', tracked), _repo)
            : TrackedFiles.Unavailable;
        TrustRoots trust = new(_packagesRoot, _temp.Combine("outside", "dotnet"), AuditedSdk.Version, _repo);
        CheckState state = new(_repo, trust, SelfPolicy: false, Tracked: trackedFiles);

        return RepositoryChecksFindings.Of(state, project, "SY-GENERATED");
    }

    private static (string, string, int, int) AtProjectFile(string message) => (message, "src/App/App.csproj", 1, 1);

    // The setup itself passes: a tracked ordinary item with its section, roots recorded, is no finding.
    [Fact]
    public void ATrackedItemUnderNoRecordedRoot_IsNoFinding()
    {
        Assert.Empty(Scan(
            ["src/App/A.cs"], sections: ["src/App/A.cs"], tracked: ["src/App/A.cs"], obj: "src/App/obj", bin: "src/App/bin"));
    }

    [Fact]
    public void ATrackedItemUnderTheRecordedObjRoot_NamesTheObjRoot()
    {
        Assert.Equal(
            [AtProjectFile(Expected("src/App/obj/Hidden.cs", "src/App/obj"))],
            Scan(["src/App/A.cs", "src/App/obj/Hidden.cs"], sections: ["src/App/A.cs"],
                tracked: ["src/App/A.cs", "src/App/obj/Hidden.cs"], obj: "src/App/obj", bin: "src/App/bin"));
    }

    // The obj root is not recorded: the bin root alone decides.
    [Fact]
    public void ATrackedItemUnderTheRecordedBinRootAlone_NamesTheBinRoot()
    {
        Assert.Equal(
            [AtProjectFile(Expected("src/App/out/Hidden.cs", "src/App/out"))],
            Scan(["src/App/out/Hidden.cs"], sections: [], tracked: ["src/App/out/Hidden.cs"], bin: "src/App/out"));
    }

    // Both roots recorded, the item lies under the bin root only: the obj test fails, the bin root is named.
    [Fact]
    public void ATrackedItemUnderTheBinRootWithBothRecorded_NamesTheBinRoot()
    {
        Assert.Equal(
            [AtProjectFile(Expected("src/App/bin/Hidden.cs", "src/App/bin"))],
            Scan(["src/App/bin/Hidden.cs"], sections: [], tracked: ["src/App/bin/Hidden.cs"], obj: "src/App/obj", bin: "src/App/bin"));
    }

    // Only the obj root recorded, the item lies under neither: no root, no finding.
    [Fact]
    public void ATrackedItemOutsideTheOnlyRecordedObjRoot_IsNoFinding() =>
        Assert.Empty(Scan(["src/App/bin/Gen.cs"], sections: ["src/App/bin/Gen.cs"], tracked: ["src/App/bin/Gen.cs"], obj: "src/App/obj"));

    // Real build output is untracked: an untracked item under either root stays skipped as build output.
    [Fact]
    public void UntrackedItemsUnderTheRecordedRoots_AreNoFinding()
    {
        Assert.Empty(Scan(
            ["src/App/A.cs", "src/App/obj/Gen.cs", "src/App/bin/Gen.cs"], sections: ["src/App/A.cs"],
            tracked: ["src/App/A.cs"], obj: "src/App/obj", bin: "src/App/bin"));
    }

    // Fails closed: with git unavailable nothing counts as tracked, so the item keeps being skipped.
    [Fact]
    public void WithGitUnavailable_AnItemUnderARecordedRoot_IsNoFinding() =>
        Assert.Empty(Scan(["src/App/obj/Hidden.cs"], sections: [], tracked: [], obj: "src/App/obj", gitAvailable: false));

    // The first tracked item under a root is the one finding; an untracked one before it is skipped.
    [Fact]
    public void TwoTrackedItemsUnderTheRoots_TheFirstIsNamed()
    {
        Assert.Equal(
            [AtProjectFile(Expected("src/App/obj/First.cs", "src/App/obj"))],
            Scan(["src/App/obj/Untracked.cs", "src/App/obj/First.cs", "src/App/bin/Second.cs"], sections: [],
                tracked: ["src/App/obj/First.cs", "src/App/bin/Second.cs"], obj: "src/App/obj", bin: "src/App/bin"));
    }

    // A build that recorded no root, or only a blank one, filters nothing: the item has its section and is no finding,
    // tracked or not.
    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void WithoutARecordedRoot_ATrackedItemUnderObj_IsNoFinding(string? obj) =>
        Assert.Empty(Scan(["src/App/obj/Gen.cs"], sections: ["src/App/obj/Gen.cs"], tracked: ["src/App/obj/Gen.cs"], obj: obj));
}
