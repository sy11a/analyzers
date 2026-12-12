using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The generated-code editorconfig of R-038 is re-read at scan time: the recompute builds the exact content the
/// package's inline task writes and compares it with the file. Every branch of that comparison is pinned here -
/// the obj/bin filter, the EF-migration value, the package-root stand-in and the exact end of the content.
/// </summary>
public sealed class GeneratedCodeConfigContentMatchesTests
{
    // The repository root the recorded paths live under, spelled the way the section names keep it on both
    // platforms: '/' on Unix, 'C:/' on Windows - the inline task rewrites the Windows separator to '/' before it
    // escapes the name, and none of these paths holds a glob metacharacter.
    private static readonly string _root = OperatingSystem.IsWindows() ? "C:/repo" : "/repo";

    private static readonly string _sourceFile = _root + "/src/App.cs";
    private static readonly string _objFile = _root + "/obj/Debug/Generated.cs";
    private static readonly string _binFile = _root + "/bin/Debug/Generated.cs";
    private static readonly string _migrationFile = _root + "/src/Migrations/20240101120000_AddWidget.cs";
    private static readonly string _packageFile = _root + "/packages/pkg/Extra.cs";
    private static readonly string _packageMigrationFile = _root + "/packages/pkg/Migrations/20240101120000_AddWidget.cs";

    // The content the inline task writes: the global header, then one section per compile item.
    private const string Header = "is_global = true\n";
    private const string Generated = "generated_code = true\n";
    private const string NotGenerated = "generated_code = false\n";

    // The section of one compile item: its full path in the spelling the section name keeps.
    private static string Section(string path) => "[" + path + "]\n";

    // A project that recorded the obj root, the bin root and the packages root the way the lint's targets record
    // them; the two roots the task filters with are optional, because a build that recorded none filters nothing.
    private static CompiledProject Project(IReadOnlyList<string> compileFiles, bool outputRoots = true, bool packageRoot = true)
    {
        Dictionary<string, string> properties = [with(StringComparer.Ordinal)];
        if (outputRoots)
        {
            properties[PackageLocation.Properties.BaseIntermediateOutputPath] = _root + "/obj";
            properties[PackageLocation.Properties.BaseOutputPath] = _root + "/bin";
        }

        if (packageRoot)
        {
            properties[PackageLocation.Properties.NuGetPackageRoot] = _root + "/packages";
        }

        return new CompiledProject("App", "net10.0", "app.sarif")
        {
            Properties = properties,
            CompileFiles = compileFiles,
        };
    }

    // The state the recompute reads: of it only the tracked set decides what a package-root item may be.
    private static CheckState State(TrackedFiles tracked) =>
        new(_root, new TrustRoots(packagesRoot: string.Empty, netCoreRoot: string.Empty, sdkVersion: null), SelfPolicy: false, Tracked: tracked);

    // The recompute under test.
    private static bool Matches(CheckState state, CompiledProject project, string actual) =>
        RepositoryChecks.GeneratedCodeConfigContentMatches(state, project, actual);

    // 1: the file the task writes starts with the global header; a file without it is not that file.
    [Fact]
    public void ContentWithoutTheGlobalHeader_IsNotAMatch()
    {
        CompiledProject project = Project([_sourceFile]);
        string actual = Section(_sourceFile) + NotGenerated;

        Assert.False(
            Matches(State(TrackedFiles.Unavailable), project, actual),
            "case 1: content without the 'is_global = true' header is never a match");
        Assert.True(
            Matches(State(TrackedFiles.Unavailable), project, Header + actual),
            "case 1: the same content with the global header matches, so the header is the only difference");
    }

    // 2: the task filters a compile item under the recorded obj root out of the content, and so does the recompute.
    [Fact]
    public void ACompileItemUnderTheRecordedObjRoot_IsSkipped()
    {
        CompiledProject project = Project([_objFile, _sourceFile]);
        string actual = Header + Section(_sourceFile) + NotGenerated;
        string withSkippedSection = Header + Section(_objFile) + NotGenerated + Section(_sourceFile) + NotGenerated;

        Assert.True(
            Matches(State(TrackedFiles.Unavailable), project, actual),
            "case 2: the item under the recorded obj root gets no section, the rest of the content matches");
        Assert.False(
            Matches(State(TrackedFiles.Unavailable), project, withSkippedSection),
            "case 2: a section for the skipped item is a mismatch");
    }

    // 3: the same filter for the recorded bin root.
    [Fact]
    public void ACompileItemUnderTheRecordedBinRoot_IsSkipped()
    {
        CompiledProject project = Project([_binFile, _sourceFile]);
        string actual = Header + Section(_sourceFile) + NotGenerated;
        string withSkippedSection = Header + Section(_binFile) + NotGenerated + Section(_sourceFile) + NotGenerated;

        Assert.True(
            Matches(State(TrackedFiles.Unavailable), project, actual),
            "case 3: the item under the recorded bin root gets no section, the rest of the content matches");
        Assert.False(
            Matches(State(TrackedFiles.Unavailable), project, withSkippedSection),
            "case 3: a section for the skipped item is a mismatch");
    }

    // 4: an ordinary item carries its own section and the task's value for it, and the content ends there.
    [Fact]
    public void AnOrdinaryItem_MatchesItsSectionAndTheFalseValue()
    {
        CompiledProject project = Project([_sourceFile]);
        string actual = Header + Section(_sourceFile) + NotGenerated;

        Assert.True(
            Matches(State(TrackedFiles.Unavailable), project, actual),
            "case 4: the item's section and its 'generated_code = false' value match, and the content ends there");
    }

    // 5: an EF Core migration outside the packages root is generated code.
    [Fact]
    public void AnEfMigrationOutsideThePackageRoot_IsGeneratedCode()
    {
        CompiledProject project = Project([_migrationFile]);
        string actual = Header + Section(_migrationFile) + Generated;

        Assert.True(
            Matches(State(TrackedFiles.Unavailable), project, actual),
            "case 5: the migration outside the packages root carries 'generated_code = true'");
        Assert.False(
            Matches(State(TrackedFiles.Unavailable), project, Header + Section(_migrationFile) + NotGenerated),
            "case 5: the migration outside the packages root does not carry 'generated_code = false'");
    }

    // 6: the same file name inside the packages root is package content, not a migration of the repository.
    [Fact]
    public void AnEfMigrationInsideThePackageRoot_IsNotGeneratedCode()
    {
        CompiledProject project = Project([_packageMigrationFile]);
        string actual = Header + Section(_packageMigrationFile) + NotGenerated;

        Assert.True(
            Matches(State(TrackedFiles.Unavailable), project, actual),
            "case 6: the migration inside the packages root carries 'generated_code = false'");
        Assert.False(
            Matches(State(TrackedFiles.Unavailable), project, Header + Section(_packageMigrationFile) + Generated),
            "case 6: the migration inside the packages root does not carry 'generated_code = true'");
    }

    // 7: the task filtered the package file by its NuGetPackageId metadata, which the packages-root stand-in cannot
    // see: an untracked item there may be absent from the content.
    [Fact]
    public void APackageItemWithoutItsSection_IsToleratedWhenItIsUntracked()
    {
        CompiledProject project = Project([_packageFile, _sourceFile]);
        string actual = Header + Section(_sourceFile) + NotGenerated;

        Assert.True(
            Matches(State(TrackedFiles.Unavailable), project, actual),
            "case 7: the untracked package item's section may be absent, the rest of the content matches");
    }

    // 8: a tracked file under the packages root is repository source: its section has to be there like any other.
    [Fact]
    public void APackageItemWithoutItsSection_IsAMismatchWhenItIsTracked()
    {
        CompiledProject project = Project([_packageFile, _sourceFile]);
        string actual = Header + Section(_sourceFile) + NotGenerated;
        TrackedFiles tracked = TrackedFiles.FromGitOutput("packages/pkg/Extra.cs", _root);

        Assert.False(
            Matches(State(tracked), project, actual),
            "case 8: the tracked package item's section may not be absent");
    }

    // 9: an item that is no package content must have its section.
    [Fact]
    public void AnOrdinaryItemWithoutItsSection_IsAMismatch()
    {
        CompiledProject project = Project([_sourceFile]);

        Assert.False(
            Matches(State(TrackedFiles.Unavailable), project, Header),
            "case 9: the item's section may not be absent");
        Assert.True(
            Matches(State(TrackedFiles.Unavailable), project, Header + Section(_sourceFile) + NotGenerated),
            "case 9: the same item with its section matches, so the section is the only difference");
    }

    // 10: the section is there, but its value is not the task's value for that item.
    [Fact]
    public void ASectionWithAnotherValue_IsAMismatch()
    {
        CompiledProject project = Project([_sourceFile]);

        Assert.False(
            Matches(State(TrackedFiles.Unavailable), project, Header + Section(_sourceFile) + Generated),
            "case 10: the ordinary item does not carry 'generated_code = true'");
        Assert.False(
            Matches(State(TrackedFiles.Unavailable), project, Header + Section(_sourceFile)),
            "case 10: the value line may not be missing");
        Assert.True(
            Matches(State(TrackedFiles.Unavailable), project, Header + Section(_sourceFile) + NotGenerated),
            "case 10: the task's own value for the item matches");
    }

    // 11: the content ends where the last section ends; anything after it is a mismatch.
    [Fact]
    public void ContentAfterTheLastSection_IsAMismatch()
    {
        CompiledProject project = Project([_sourceFile]);
        string actual = Header + Section(_sourceFile) + NotGenerated + "# an extra line\n";

        Assert.False(
            Matches(State(TrackedFiles.Unavailable), project, actual),
            "case 11: content after the last section is a mismatch");
        Assert.True(
            Matches(State(TrackedFiles.Unavailable), project, Header + Section(_sourceFile) + NotGenerated),
            "case 11: the content without the extra line matches, so the extra line is the only difference");
    }

    // 12: a build that recorded no obj and no bin root filters nothing, so every item needs its section.
    [Fact]
    public void WithoutARecordedObjOrBinRoot_EveryItemNeedsItsSection()
    {
        CompiledProject project = Project([_objFile], outputRoots: false);

        Assert.False(
            Matches(State(TrackedFiles.Unavailable), project, Header),
            "case 12: without a recorded obj root the item under it needs its section");
        Assert.True(
            Matches(State(TrackedFiles.Unavailable), project, Header + Section(_objFile) + NotGenerated),
            "case 12: the item has its section and the content ends there");
    }

    // 12b: without a recorded packages root an item under the packages folder is an ordinary item.
    [Fact]
    public void WithoutARecordedPackagesRoot_AnItemUnderItNeedsItsSection()
    {
        CompiledProject project = Project([_packageFile], packageRoot: false);

        Assert.False(
            Matches(State(TrackedFiles.Unavailable), project, Header),
            "case 12: without a recorded packages root the item under it is ordinary and needs its section");
    }

    // 13: a project without compile items writes the header alone.
    [Fact]
    public void AProjectWithoutCompileItems_MatchesTheHeaderAlone()
    {
        CompiledProject project = Project([]);

        Assert.True(
            Matches(State(TrackedFiles.Unavailable), project, Header),
            "case 13: a project without compile items writes the header alone");
    }
}
