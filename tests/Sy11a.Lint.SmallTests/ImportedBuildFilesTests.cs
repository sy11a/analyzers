using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1246 ruling 1: <see cref="ImportedBuildFiles.InRepository"/>, the one filter the anchor side and the profile change
/// share, keeps a project's recorded imports that are absolute, under the repository root, not the project file and not
/// build output (<see cref="CompiledProject.IsBuildOutput(string, TrackedFiles)"/>), in import order, each with its full
/// path (the root as given joined with the key) and its repository-relative key. It reads no file: a recorded import
/// that is gone is kept. The tracked set is git's output parsed in memory; no git runs.
/// </summary>
public sealed class ImportedBuildFilesTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _repo;

    public ImportedBuildFilesTests()
    {
        _repo = _temp.Combine("repo");
        _ = Directory.CreateDirectory(_repo);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void AnImportUnderTheRoot_IsKeptWithItsFullPathAndRelativeKey()
    {
        InRepositoryImport kept = Assert.Single(Kept(ProjectImporting([SdkImport, Absolute("eng/tier.props")]), Tracked([])));

        Assert.Equal(Absolute("eng/tier.props"), kept.Path);
        Assert.Equal("eng/tier.props", kept.Relative);
    }

    [Fact]
    public void TheImportsKeepTheirOrder_AndAMissingFileIsKept()
    {
        string missing = Absolute("eng/gone.props");

        List<InRepositoryImport> kept = Kept(ProjectImporting([Absolute("eng/b.props"), missing, Absolute("a.props")]), Tracked([]));

        Assert.False(File.Exists(missing));
        Assert.Equal(["eng/b.props", "eng/gone.props", "a.props"], kept.Select(static k => k.Relative), StringComparer.Ordinal);
    }

    [Fact]
    public void TheProjectFileItself_IsLeftOut()
    {
        InRepositoryImport kept = Assert.Single(Kept(ProjectImporting([Absolute("App/App.csproj"), Absolute("App/Local.props")]), Tracked([])));

        Assert.Equal("App/Local.props", kept.Relative);
    }

    [Fact]
    public void AnUntrackedImportUnderAnIntermediateOrOutputDirectory_IsLeftOutAsBuildOutput()
    {
        CompiledProject project = ProjectImporting([Absolute("App/obj/App.csproj.nuget.g.props"), Absolute("App/out/Gen.props"), Absolute("App/Local.props")]) with
        {
            IntermediateDirectories = [Absolute("App/obj")],
            OutputDirectories = [Absolute("App/out")],
        };

        InRepositoryImport kept = Assert.Single(Kept(project, Tracked([])));

        Assert.Equal("App/Local.props", kept.Relative);
    }

    // Build output is untracked: a tracked import under a recorded directory is source and is kept.
    [Fact]
    public void ATrackedImportUnderTheIntermediateDirectory_IsKept()
    {
        CompiledProject project = ProjectImporting([Absolute("App/obj/Tracked.props")]) with { IntermediateDirectories = [Absolute("App/obj")] };

        InRepositoryImport kept = Assert.Single(Kept(project, Tracked(["App/obj/Tracked.props"])));

        Assert.Equal("App/obj/Tracked.props", kept.Relative);
    }

    // The rule is the recorded directories, not the name: with none recorded an obj/ import is kept.
    [Fact]
    public void AnObjImportWithoutARecordedDirectory_IsKept()
    {
        InRepositoryImport kept = Assert.Single(Kept(ProjectImporting([Absolute("App/obj/App.csproj.nuget.g.props")]), Tracked([])));

        Assert.Equal("App/obj/App.csproj.nuget.g.props", kept.Relative);
    }

    // With git unavailable the project directory's bin/ and obj/ stand in for the recorded directories.
    [Fact]
    public void WithGitUnavailable_TheProjectsBinAndObj_AreLeftOut()
    {
        CompiledProject project = ProjectImporting([Absolute("App/obj/A.props"), Absolute("App/bin/B.props"), Absolute("eng/tier.props")]);

        InRepositoryImport kept = Assert.Single(Kept(project, TrackedFiles.Unavailable));

        Assert.Equal("eng/tier.props", kept.Relative);
    }

    [Fact]
    public void ImportsOutsideTheRootAndRelativeImports_AreLeftOut()
    {
        string outside = _temp.Combine("outside", "eng", "tier.props");
        string sibling = _temp.Combine("repo-sibling", "tier.props");

        Assert.Empty(Kept(ProjectImporting([SdkImport, outside, sibling, "eng/tier.props", string.Empty]), Tracked([])));
    }

    // The key is the normalised repository-relative path, the full path the root as given joined with it.
    [Fact]
    public void TheRelativeKey_IsNormalised_AndThePathJoinsTheRootAsGiven()
    {
        string root = _repo + Path.DirectorySeparatorChar;
        string spelled = string.Join(Path.DirectorySeparatorChar, _repo, "eng", "..", "eng", ".", "tier.props");

        InRepositoryImport kept = Assert.Single(ImportedBuildFiles.InRepository(ProjectImporting([spelled]), Tracked([]), root));

        Assert.Equal("eng/tier.props", kept.Relative);
        Assert.Equal(Path.Combine(root, "eng", "tier.props"), kept.Path);
    }

    [Fact]
    public void NullArguments_Throw()
    {
        CompiledProject project = ProjectImporting([]);
        TrackedFiles tracked = Tracked([]);

        _ = Assert.Throws<ArgumentNullException>(() => ImportedBuildFiles.InRepository(null!, tracked, _repo));
        _ = Assert.Throws<ArgumentNullException>(() => ImportedBuildFiles.InRepository(project, null!, _repo));
        _ = Assert.Throws<ArgumentNullException>(() => ImportedBuildFiles.InRepository(project, tracked, null!));
    }

    private string Absolute(string relative) => Path.Combine(_repo, relative.Replace('/', Path.DirectorySeparatorChar));

    private CompiledProject ProjectImporting(string[] imports) =>
        new("App", "net10.0", string.Empty, Absolute("App/App.csproj")) { Imports = Imports(imports) };

    private TrackedFiles Tracked(string[] tracked) => TrackedFiles.FromGitOutput(string.Join('\0', tracked), _repo);

    private List<InRepositoryImport> Kept(CompiledProject project, TrackedFiles tracked) =>
        [.. ImportedBuildFiles.InRepository(project, tracked, _repo)];
}
