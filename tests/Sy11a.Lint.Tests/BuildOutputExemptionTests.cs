using System.Globalization;
using Sy11a.Gate;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// A config or compiled file is build output only when it lies under its own project's recorded
/// intermediate or output directory and git does not track it; everything else is scanned.
/// </summary>
public sealed class BuildOutputExemptionTests : IDisposable
{
    private const string Config = "config";
    private const string Compile = "compile";

    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private static string RuleOf(string kind) => kind is Config ? "SY-GENERATED" : "SY-PRAGMA";

    private static int LineOf(string kind) => kind is Config ? 1 : 2;

    private string ProjectFile => _repo.FullPath("src/App/App.csproj");

    private static string Write(string kind, string fullPath)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllLines(fullPath, kind is Config ? ["generated_code = true"] : ["class A { }", "#pragma warning disable"]);
        return fullPath;
    }

    private CompiledProject Project(CompiledProject p, string kind, string[] files, string[] intermediate, string[] output)
    {
        // The package's own globalconfig stays recorded so the project keeps the policy applied.
        CompiledProject withFiles = kind is Config ? p with { ConfigFiles = [_repo.MainConfigPath, .. files] } : p with { CompileFiles = files };
        return withFiles with
        {
            IntermediateDirectories = intermediate,
            OutputDirectories = output,
            ProjectPath = ProjectFile,
        };
    }

    private void AddProject(string name, string kind, string[] files, string[] intermediate, string[] output) =>
        _ = _repo.AddScanned(name, "net10.0", p => Project(p, kind, files, intermediate, output));

    // Writes the project file of App and answers its full path, for the files the test tracks.
    private string WrittenProjectFile()
    {
        _ = _repo.WriteSource("src/App/App.csproj", "<Project />");
        return ProjectFile;
    }

    private static string Expected(string kind, string relativePath) =>
        string.Create(CultureInfo.InvariantCulture, $"{relativePath}:{LineOf(kind)}:1");

    // Build output is exempt for compiled files only. Config files are scanned wherever they live (M4 review 3
    // finding 6: a generated obj/*.globalconfig can lower a gated rule), so the same file is a finding for config.
    private void AssertSkippedWhenCompiled(string kind, string relativePath)
    {
        IReadOnlyList<Finding> findings = _repo.Build().Findings;

        if (kind is Config)
        {
            Assert.Equal(Expected(kind, relativePath), FindingFormat.Where(Assert.Single(findings)));
        }
        else
        {
            Assert.Empty(findings);
        }
    }

    [Theory]
    [InlineData(Config, true)]
    [InlineData(Config, false)]
    [InlineData(Compile, true)]
    [InlineData(Compile, false)]
    public async Task UntrackedFileUnderTheRecordedDirectory_IsSkippedAsync(string kind, bool intermediate)
    {
        string file = Write(kind, _repo.FullPath("src/App/obj/Debug/gen.txt"));
        await _repo.TrackAsync(WrittenProjectFile());
        string recorded = _repo.FullPath("src/App/obj/");
        AddProject("App", kind, [file], intermediate ? [recorded] : [], intermediate ? [] : [recorded]);

        AssertSkippedWhenCompiled(kind, "src/App/obj/Debug/gen.txt");
    }

    [Theory]
    [InlineData(Config, true)]
    [InlineData(Config, false)]
    [InlineData(Compile, true)]
    [InlineData(Compile, false)]
    public async Task TrackedFileUnderTheRecordedDirectory_IsScannedAndItsUntrackedNeighbourIsNotAsync(string kind, bool intermediate)
    {
        string tracked = Write(kind, _repo.FullPath("src/App/obj/tracked.txt"));
        string untracked = Write(kind, _repo.FullPath("src/App/obj/untracked.txt"));
        await _repo.TrackAsync(WrittenProjectFile(), tracked);
        string recorded = _repo.FullPath("src/App/obj/");
        AddProject("App", kind, [tracked, untracked], intermediate ? [recorded] : [], intermediate ? [] : [recorded]);

        IReadOnlyList<Finding> findings = _repo.Build().Findings;

        Assert.All(findings, f => Assert.Equal(RuleOf(kind), f.RuleId));
        string[] where = [.. findings.Select(f => FindingFormat.Where(f)).Order(StringComparer.Ordinal)];
        if (kind is Config)
        {
            Assert.Equal([Expected(kind, "src/App/obj/tracked.txt"), Expected(kind, "src/App/obj/untracked.txt")], where);
        }
        else
        {
            Assert.Equal([Expected(kind, "src/App/obj/tracked.txt")], where);
        }
    }

    [Theory]
    [InlineData(Config)]
    [InlineData(Compile)]
    public async Task TrackedFileInAProjectFolderRecordedAsItsOutputDirectory_IsScannedAsync(string kind)
    {
        string file = Write(kind, _repo.FullPath("src/App/Hidden.txt"));
        await _repo.TrackAsync(WrittenProjectFile(), file);
        AddProject("App", kind, [file], [], [_repo.FullPath("src/App/")]);

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(Expected(kind, "src/App/Hidden.txt"), FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData(Config)]
    [InlineData(Compile)]
    public async Task UntrackedFileInAProjectFolderRecordedAsItsOutputDirectory_IsSkippedWhenGitIsAvailableAsync(string kind)
    {
        string file = Write(kind, _repo.FullPath("src/App/Hidden.txt"));
        await _repo.TrackAsync(WrittenProjectFile());
        AddProject("App", kind, [file], [], [_repo.FullPath("src/App/")]);

        AssertSkippedWhenCompiled(kind, "src/App/Hidden.txt");
    }

    [Theory]
    [InlineData(Config)]
    [InlineData(Compile)]
    public async Task TheRecordedDirectoryIsThatOfTheOwnProjectOnly_IsScannedForTheOtherAsync(string kind)
    {
        string file = Write(kind, _repo.FullPath("src/App/obj/gen.txt"));
        await _repo.TrackAsync(WrittenProjectFile());
        AddProject("App", kind, [file], [_repo.FullPath("src/App/obj/")], []);
        AddProject("Other", kind, [file], [], []);

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(kind is Config ? ["App", "Other"] : ["Other"], finding.Projects);
    }

    [Theory]
    [InlineData(Config, false)]
    [InlineData(Config, true)]
    [InlineData(Compile, false)]
    [InlineData(Compile, true)]
    public async Task UntrackedFileUnderABinFolderThatIsNotTheProjectsOwn_IsScannedAsync(string kind, bool gitAvailable)
    {
        string file = Write(kind, _repo.FullPath("src/Other/bin/gen.txt"));
        if (gitAvailable)
        {
            await _repo.TrackAsync(WrittenProjectFile());
        }

        AddProject("App", kind, [file], [_repo.FullPath("src/App/obj/")], [_repo.FullPath("src/App/bin/")]);

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(Expected(kind, "src/Other/bin/gen.txt"), FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData(Config, false)]
    [InlineData(Config, true)]
    [InlineData(Compile, false)]
    [InlineData(Compile, true)]
    public async Task FileInASiblingWhoseNameOnlyStartsLikeTheRecordedDirectory_IsScannedAsync(string kind, bool gitAvailable)
    {
        string file = Write(kind, _repo.FullPath("src/App/obj2/gen.txt"));
        if (gitAvailable)
        {
            await _repo.TrackAsync(WrittenProjectFile());
        }

        AddProject("App", kind, [file], [_repo.FullPath("src/App/obj")], []);

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(Expected(kind, "src/App/obj2/gen.txt"), FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData(Config, true)]
    [InlineData(Config, false)]
    [InlineData(Compile, true)]
    [InlineData(Compile, false)]
    public void GitUnavailable_ARealObjOrBinOfTheProjectStillExempts(string kind, bool intermediate)
    {
        string file = Write(kind, _repo.FullPath("src/App/obj/Debug/gen.txt"));
        string recorded = _repo.FullPath("src/App/obj/");
        AddProject("App", kind, [file], intermediate ? [recorded] : [], intermediate ? [] : [recorded]);

        AssertSkippedWhenCompiled(kind, "src/App/obj/Debug/gen.txt");
    }

    [Theory]
    [InlineData(Config, "src/App/bin/gen.txt", true)]
    [InlineData(Config, "src/App/obj/gen.txt", true)]
    [InlineData(Config, "src/App/out/gen.txt", false)]
    [InlineData(Config, "artifacts/gen.txt", false)]
    [InlineData(Config, "src/App/binX/gen.txt", false)]
    [InlineData(Config, "src/App/objects/gen.txt", false)]
    [InlineData(Compile, "src/App/bin/gen.txt", true)]
    [InlineData(Compile, "src/App/obj/gen.txt", true)]
    [InlineData(Compile, "src/App/out/gen.txt", false)]
    [InlineData(Compile, "artifacts/gen.txt", false)]
    [InlineData(Compile, "src/App/binX/gen.txt", false)]
    [InlineData(Compile, "src/App/objects/gen.txt", false)]
    [InlineData(Config, "artifacts/bin/App/gen.txt", false)]
    [InlineData(Config, "src/Other/obj/gen.txt", false)]
    [InlineData(Compile, "artifacts/bin/App/gen.txt", false)]
    [InlineData(Compile, "src/Other/obj/gen.txt", false)]
    public void GitUnavailable_OnlyTheProjectsOwnBinAndObjExempt(string kind, string path, bool exempt)
    {
        string file = Write(kind, _repo.FullPath(path));
        AddProject(
            "App",
            kind,
            [file],
            [_repo.FullPath("src/App/obj/"), _repo.FullPath("src/App/out/"), _repo.FullPath("artifacts/"), _repo.FullPath("src/Other/obj/")],
            [_repo.FullPath("src/App/bin/"), _repo.FullPath("src/App/out/"), _repo.FullPath("artifacts/"), _repo.FullPath("artifacts/bin/App/")]);

        IReadOnlyList<Finding> findings = _repo.Build().Findings;

        if (exempt && kind is Compile)
        {
            Assert.Empty(findings);
        }
        else
        {
            Assert.Equal(Expected(kind, path), FindingFormat.Where(Assert.Single(findings)));
        }
    }

    [Theory]
    [InlineData(Config, "src/App/bin/gen.txt")]
    [InlineData(Config, "src/App/obj/gen.txt")]
    [InlineData(Compile, "src/App/bin/gen.txt")]
    [InlineData(Compile, "src/App/obj/gen.txt")]
    public void GitUnavailable_ProjectsBinAndObjExemptEvenWhenNotRecorded(string kind, string path)
    {
        string file = Write(kind, _repo.FullPath(path));
        AddProject("App", kind, [file], [], []);

        AssertSkippedWhenCompiled(kind, path);
    }

    [Theory]
    [InlineData(Config, "src/App/obj/gen.txt")]
    [InlineData(Config, "src/App/bin/gen.txt")]
    [InlineData(Compile, "src/App/obj/gen.txt")]
    [InlineData(Compile, "src/App/bin/gen.txt")]
    public void GitUnavailable_WithoutAProjectPathNothingIsExempt(string kind, string path)
    {
        string file = Write(kind, _repo.FullPath(path));
        _ = _repo.AddScanned("App", "net10.0", p => (kind is Config ? p with { ConfigFiles = [_repo.MainConfigPath, file] } : p with { CompileFiles = [file] }) with
        {
            IntermediateDirectories = [_repo.FullPath("src/App/obj/")],
            OutputDirectories = [_repo.FullPath("src/App/bin/")],
        });

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(Expected(kind, path), FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData(Config, "src/App/")]
    [InlineData(Config, "")]
    [InlineData(Compile, "src/App/")]
    [InlineData(Compile, "")]
    public void GitUnavailable_ARecordedDirectoryThatContainsTheProjectFileOrTheRepositoryRootIsIgnored(string kind, string directory)
    {
        string file = Write(kind, _repo.FullPath("src/App/Hidden.txt"));
        AddProject("App", kind, [file], [], [_repo.FullPath(directory)]);

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(Expected(kind, "src/App/Hidden.txt"), FindingFormat.Where(finding));
    }

    [Theory]
    [InlineData(Config)]
    [InlineData(Compile)]
    public void GitUnavailable_AnIgnoredDirectoryDoesNotStopTheOthersFromExempting(string kind)
    {
        string file = Write(kind, _repo.FullPath("src/App/obj/gen.txt"));
        AddProject("App", kind, [file], [_repo.FullPath("src/App/obj/")], [_repo.FullPath("src/App/")]);

        AssertSkippedWhenCompiled(kind, "src/App/obj/gen.txt");
    }

    [Theory]
    [InlineData(Config, false)]
    [InlineData(Config, true)]
    [InlineData(Compile, false)]
    [InlineData(Compile, true)]
    public async Task FileOutsideTheRepository_IsScannedAndReportedAtItsMakeRepoRelativePathAsync(string kind, bool gitAvailable)
    {
        string file = Write(kind, _repo.OutsidePath(kind is Config ? ".editorconfig" : "Outside.cs"));
        if (gitAvailable)
        {
            await _repo.TrackAsync(WrittenProjectFile());
        }

        AddProject("App", kind, [file], [_repo.FullPath("src/App/obj/")], [_repo.FullPath("src/App/bin/")]);

        Finding finding = Assert.Single(_repo.Build().Findings);

        Assert.Equal(RuleOf(kind), finding.RuleId);
        Assert.Equal(Expected(kind, PathHelper.MakeRepoRelative(file, _repo.Root)), FindingFormat.Where(finding));
    }
}
