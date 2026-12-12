using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Cli.Profile;
using Sy11a.Lint.Report;
using static Sy11a.Lint.Tests.EvidenceBuilder;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1246 ruling 1 follow-up: <see cref="ProfileImportedChange.Widen"/> adds to the profile run's change, as a whole new
/// file, every import <see cref="ImportedBuildFiles.InRepository"/> keeps (under the repository root, not the project
/// file, not build output: untracked under the recorded intermediate or output directories) that is not tracked and
/// not yet in the change. An ignored file that is not build output joins, and so does a recorded import that is gone
/// (no existence check). Tracked imports keep their diff lines, build output, outside and relative imports stay out,
/// an import already in the change keeps its entry, and an unavailable tracked listing leaves the change as it is.
/// The tracked and ignored sets are git's output parsed in memory (<see cref="TrackedFiles.FromGitOutput"/>); no git
/// runs.
/// </summary>
public sealed class ProfileImportedChangeTests : IDisposable
{
    private const string RestoreProps = "App/obj/App.csproj.nuget.g.props";

    private readonly TempDirectory _temp = new();
    private readonly string _repo;

    public ProfileImportedChangeTests()
    {
        _repo = _temp.Combine("repo");
        _ = Directory.CreateDirectory(_repo);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void AnUntrackedImportInTheRepository_JoinsTheChangeAsAWholeFile()
    {
        string import = WriteInRepo("eng/tier.props");
        WorkingTreeChange change = Change(("App/App.csproj", Ranges(1, 2)));

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Evidence([import]), Tracked(["App/App.csproj"]), _repo);

        Assert.NotSame(change, widened);
        Assert.True(widened.Lines.IsChanged("eng/tier.props"));
        Assert.True(widened.Lines.IsWholeFile("eng/tier.props"));
        Assert.True(widened.Lines.Touches("eng/tier.props", 3, 3));
        Assert.Empty(widened.Lines.Files["eng/tier.props"].Ranges);
        Assert.Null(widened.GetBasePath("eng/tier.props"));
        Assert.Equal(2, widened.Lines.Files.Count);
    }

    [Fact]
    public void TheWidenedChange_KeepsTheBaseRefShaRenamesAndTheExistingEntries()
    {
        string import = WriteInRepo("eng/tier.props");
        ChangedFileLines existing = new(WholeFile: false, [new ChangedLineRange(4, 6)]) { Deletions = [9] };
        WorkingTreeChange change = new("origin/master", "abc123", new ChangedLines(new Dictionary<string, ChangedFileLines>(StringComparer.Ordinal)
        {
            ["App/New.cs"] = existing,
        }, NoRepositoryRoot.Value))
        {
            Renames = new Dictionary<string, string>(StringComparer.Ordinal) { ["App/New.cs"] = "App/Old.cs" },
        };

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Evidence([import]), Tracked(["App/New.cs"]), _repo);

        Assert.Equal("origin/master", widened.BaseRef);
        Assert.Equal("abc123", widened.BaseSha);
        Assert.Equal("App/Old.cs", widened.GetBasePath("App/New.cs"));
        Assert.Same(existing, widened.Lines.Files["App/New.cs"]);
        Assert.True(widened.Lines.TouchesOrDeletesWithin("App/New.cs", 8, 10));
        Assert.False(widened.Lines.Touches("App/New.cs", 7, 8));
        Assert.True(widened.Lines.IsWholeFile("eng/tier.props"));
    }

    [Fact]
    public void ATrackedImport_KeepsItsDiffLines_AndIsNotWidenedToTheWholeFile()
    {
        string tracked = WriteInRepo("eng/tier.props");
        string untracked = WriteInRepo("eng/new.props");
        ChangedFileLines diff = new(WholeFile: false, [new ChangedLineRange(5, 5)]);
        WorkingTreeChange change = Change(("eng/tier.props", diff));

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Evidence([tracked, untracked]), Tracked(["eng/tier.props"]), _repo);

        Assert.True(widened.Lines.IsWholeFile("eng/new.props"));
        Assert.False(widened.Lines.IsWholeFile("eng/tier.props"));
        Assert.Same(diff, widened.Lines.Files["eng/tier.props"]);
        Assert.False(widened.Lines.Touches("eng/tier.props", 3, 3));
        Assert.Equal("eng/tier.props", widened.GetBasePath("eng/tier.props"));
    }

    [Fact]
    public void ATrackedImportOutsideTheChange_StaysOut() =>
        AssertStaysOut(WidenProjectChange([WriteInRepo("eng/tier.props")], Tracked(["eng/tier.props", "App/App.csproj"])), "eng/tier.props");

    // An ignored file that is not build output (an eng/local.props in .gitignore) is one a finding anchors at, so it
    // joins: it did not exist at the base.
    [Fact]
    public void AnIgnoredImportThatIsNotBuildOutput_JoinsAsAWholeFile()
    {
        string ignored = WriteInRepo("eng/local.props");

        (WorkingTreeChange change, WorkingTreeChange widened) = WidenProjectChange(
            [ignored], Tracked(["App/App.csproj"], ignored: [Absolute("eng/local.props")]));

        AssertJoinsBesideTheProjectFile(change, widened, "eng/local.props");
    }

    // The record proves the file was there at evaluation; a file the build deleted still set what it set.
    [Fact]
    public void ARecordedButMissingImport_JoinsAsAWholeFile()
    {
        string missing = Absolute("eng/gone.props");

        (WorkingTreeChange change, WorkingTreeChange widened) = WidenProjectChange([missing], Tracked(["App/App.csproj"]));

        Assert.False(File.Exists(missing));
        AssertJoinsBesideTheProjectFile(change, widened, "eng/gone.props");
    }

    // Restore's obj/*.nuget.g.props sits under the recorded BaseIntermediateOutputPath: build output, out.
    [Fact]
    public void AnIgnoredRestoreImportUnderTheRecordedIntermediatePath_StaysOutAsBuildOutput() =>
        AssertRestoreImportStaysOut(Tracked(["App/App.csproj"], ignored: [Absolute("App/obj") + "/"]));

    // Ignored or not: build output is decided by the recorded directory, not by .gitignore.
    [Fact]
    public void AnUnignoredRestoreImportUnderTheRecordedIntermediatePath_StaysOutAsBuildOutput() =>
        AssertRestoreImportStaysOut(Tracked(["App/App.csproj"]));

    // The rule is build output, not the name: with no intermediate path recorded the same obj/ file joins.
    [Fact]
    public void AnObjImportWithoutARecordedIntermediatePath_Joins()
    {
        (WorkingTreeChange change, WorkingTreeChange widened) = WidenProjectChange([WriteInRepo(RestoreProps)], Tracked(["App/App.csproj"]));

        AssertJoinsBesideTheProjectFile(change, widened, RestoreProps);
    }

    [Fact]
    public void AnImportOutsideTheRepository_StaysOut()
    {
        string outside = _temp.WriteFile(Path.Combine("outside", "eng", "tier.props"), "<Project />\n");
        string sibling = _temp.WriteFile(Path.Combine("repo-sibling", "tier.props"), "<Project />\n");

        (WorkingTreeChange change, WorkingTreeChange widened) = WidenProjectChange([outside, sibling, SdkImport], Tracked(["App/App.csproj"]));

        Assert.Same(change, widened);
        _ = Assert.Single(widened.Lines.Files);
    }

    [Fact]
    public void ARelativeImport_StaysOut()
    {
        _ = WriteInRepo("eng/tier.props");

        AssertStaysOut(WidenProjectChange(["eng/tier.props"], Tracked(["App/App.csproj"])), "eng/tier.props");
    }

    [Fact]
    public void AnUntrackedImportAlreadyInTheChange_KeepsItsEntry()
    {
        string import = WriteInRepo("eng/tier.props");
        ChangedFileLines existing = new(WholeFile: false, [new ChangedLineRange(2, 2)]);
        WorkingTreeChange change = Change(("eng/tier.props", existing));

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Evidence([import]), Tracked(["App/App.csproj"]), _repo);

        Assert.Same(change, widened);
        Assert.Same(existing, widened.Lines.Files["eng/tier.props"]);
        Assert.False(widened.Lines.IsWholeFile("eng/tier.props"));
    }

    [Fact]
    public void AnImportTwoProjectsShare_JoinsTheChangeOnce()
    {
        string import = WriteInRepo("eng/tier.props");
        BuildEvidence evidence = Record(
        [
            Project(Absolute("App/App.csproj"), "net10.0", [], imports: [SdkImport, import]),
            Project(Absolute("Lib/Lib.csproj"), "net10.0", [], imports: [import, import]),
        ]);

        AssertSingleWholeFile(ProfileImportedChange.Widen(Change(), evidence, Tracked([]), _repo), "eng/tier.props");
    }

    [Fact]
    public void TheTrackedListingUnavailable_LeavesTheChangeAsItIs() =>
        AssertStaysOut(WidenProjectChange([WriteInRepo("eng/tier.props")], TrackedFiles.Unavailable), "eng/tier.props");

    [Fact]
    public void NoBuildRecord_LeavesTheChangeAsItIs()
    {
        _ = WriteInRepo("eng/tier.props");
        WorkingTreeChange change = ProjectFileChange();

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, evidence: null, Tracked([]), _repo);

        Assert.Same(change, widened);
    }

    [Fact]
    public void ARecordWithNoProjects_LeavesTheChangeAsItIs()
    {
        WorkingTreeChange change = ProjectFileChange();

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Record([]), Tracked([]), _repo);

        Assert.Same(change, widened);
    }

    [Fact]
    public void NullArguments_Throw()
    {
        WorkingTreeChange change = Change();
        TrackedFiles tracked = Tracked([]);

        _ = Assert.Throws<ArgumentNullException>(() => ProfileImportedChange.Widen(null!, evidence: null, tracked, _repo));
        _ = Assert.Throws<ArgumentNullException>(() => ProfileImportedChange.Widen(change, evidence: null, null!, _repo));
        _ = Assert.Throws<ArgumentNullException>(() => ProfileImportedChange.Widen(change, evidence: null, tracked, null!));
    }

    [Fact]
    public void ABackslashKeyInTheChange_KeepsItsNormalisedKeyAndDiskPath()
    {
        // #841: on Linux and macOS '\' is a legal file-name character; the change keys it as '/', and GetDiskPath
        // gives the raw backslash name back. The rebuilt map must answer both the same way.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "'\\' is a separator on Windows, not a file-name character");
        string import = WriteInRepo("eng/tier.props");
        ChangedFileLines existing = new(WholeFile: false, [new ChangedLineRange(3, 4)]);
        WorkingTreeChange change = Change(("App\\a\\b.cs", existing), ("App/c.cs", Ranges(1, 1)));

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Evidence([import]), Tracked([]), _repo);

        Assert.True(widened.Lines.IsWholeFile("eng/tier.props"));
        Assert.Equal(3, widened.Lines.Files.Count);
        Assert.Same(existing, widened.Lines.Files["App/a/b.cs"]);
        Assert.False(widened.Lines.Files.ContainsKey("App\\a\\b.cs"));
        Assert.Equal("App\\a\\b.cs", widened.Lines.GetDiskPath("App/a/b.cs"));
        Assert.Equal("App\\a\\b.cs", widened.Lines.GetDiskPath("App\\a\\b.cs"));
        Assert.Equal("App/c.cs", widened.Lines.GetDiskPath("App/c.cs"));
        Assert.Equal("eng/tier.props", widened.Lines.GetDiskPath("eng/tier.props"));
        Assert.Equal(change.Lines.GetDiskPath("App/a/b.cs"), widened.Lines.GetDiskPath("App/a/b.cs"));
    }

    [Fact]
    public void AnUntrackedImportWithABackslashInItsName_IsKeyedNormalised_AndReadsBackItsDiskName()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "'\\' is a separator on Windows, not a file-name character");
        string import = _temp.WriteFile(Path.Combine("repo", "eng", "we\\ird.props"), "<Project />\n");

        WorkingTreeChange widened = ProfileImportedChange.Widen(Change(), Evidence([import]), Tracked([]), _repo);

        AssertSingleWholeFile(widened, "eng/we/ird.props");
        Assert.Equal("eng/we\\ird.props", widened.Lines.GetDiskPath("eng/we/ird.props"));
    }

    [Fact]
    public void AnUntrackedImportAlreadyInTheChangeUnderABackslashKey_IsNotDuplicated()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "'\\' is a separator on Windows, not a file-name character");
        string import = WriteInRepo("eng/tier.props");
        ChangedFileLines existing = new(WholeFile: false, [new ChangedLineRange(2, 2)]);
        WorkingTreeChange change = Change(("eng\\tier.props", existing));

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Evidence([import]), Tracked([]), _repo);

        Assert.Same(change, widened);
        KeyValuePair<string, ChangedFileLines> entry = Assert.Single(widened.Lines.Files);
        Assert.Same(existing, entry.Value);
    }

    // d09901bc: a submodule bump shows only the gitlink in the diff, never a file inside it, so a tracked import under a
    // changed gitlink joins as a whole new file: a bypass the bump brings in counts as new, not in force.
    [Fact]
    public void ATrackedImportUnderAChangedGitlink_JoinsAsAWholeNewFile()
    {
        string import = WriteInRepo("sub/eng/tier.props");
        WorkingTreeChange change = Change(("App/App.csproj", Ranges(1, 1)), ("sub", Gitlink()));

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Evidence([import]), Tracked(["App/App.csproj", "sub/eng/tier.props"]), _repo);

        Assert.NotSame(change, widened);
        Assert.True(widened.Lines.IsWholeFile("sub/eng/tier.props"));
        Assert.True(widened.Lines.Touches("sub/eng/tier.props", 3, 3));
        Assert.True(widened.Lines.Files["sub"].IsGitlink);
        Assert.Equal(3, widened.Lines.Files.Count);
    }

    // A gitlink the diff did not move leaves its tracked imports judged by their (empty) diff: in force, out.
    [Fact]
    public void ATrackedImportUnderAnUnchangedGitlink_StaysOut() =>
        AssertStaysOut(WidenProjectChange([WriteInRepo("sub/eng/tier.props")], Tracked(["App/App.csproj", "sub/eng/tier.props"])), "sub/eng/tier.props");

    // The gitlink covers its own segment only: a tracked import in a sibling directory that shares its name prefix stays out.
    [Fact]
    public void ATrackedImportBesideAChangedGitlink_StaysOut()
    {
        string import = WriteInRepo("subx/tier.props");
        WorkingTreeChange change = Change(("App/App.csproj", Ranges(1, 1)), ("sub", Gitlink()));

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Evidence([import]), Tracked(["App/App.csproj", "subx/tier.props"]), _repo);

        Assert.Same(change, widened);
        Assert.False(widened.Lines.IsChanged("subx/tier.props"));
    }

    // A changed entry that is no gitlink (a plain file edit) does not widen what is under its path.
    [Fact]
    public void ATrackedImportUnderAChangedEntryThatIsNoGitlink_StaysOut()
    {
        string import = WriteInRepo("sub/eng/tier.props");
        WorkingTreeChange change = Change(("App/App.csproj", Ranges(1, 1)), ("sub", Ranges(1, 1)));

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Evidence([import]), Tracked(["App/App.csproj", "sub/eng/tier.props"]), _repo);

        Assert.Same(change, widened);
    }

    // 0f661290: two spellings of the gitlink collapse into one whole-file key and the flag survives, so the import under
    // it still joins.
    [Fact]
    public void ATrackedImportUnderAGitlinkWhoseSpellingsCollapsed_StillJoinsAsAWholeNewFile()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "'\\' is a separator on Windows, not a file-name character");
        string import = WriteInRepo("a/sub/eng/tier.props");
        WorkingTreeChange change = Change(("a\\sub", Ranges(1, 1)), ("a/sub", Gitlink()));

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Evidence([import]), Tracked(["a/sub/eng/tier.props"]), _repo);

        Assert.True(change.Lines.Files["a/sub"].IsGitlink);
        Assert.True(widened.Lines.IsWholeFile("a/sub/eng/tier.props"));
    }

    // The case rule: on Windows and macOS an import spelled with another case is the tracked file, not a new one.
    [Fact]
    public void ATrackedImportSpelledWithAnotherCase_IsTracked_OnWindowsAndMacOS()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), "Linux file systems are case-sensitive");
        _ = WriteInRepo("eng/tier.props");

        AssertStaysOut(WidenProjectChange([Absolute("ENG/Tier.props")], Tracked(["eng/tier.props", "App/App.csproj"])), "eng/tier.props");
    }

    // On Linux another case is another file: untracked, so it joins as new.
    [Fact]
    public void AnImportSpelledWithAnotherCase_IsAnotherUntrackedFile_OnLinux()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Windows and macOS file systems are case-insensitive");
        _ = WriteInRepo("eng/tier.props");

        (WorkingTreeChange change, WorkingTreeChange widened) = WidenProjectChange([Absolute("ENG/Tier.props")], Tracked(["eng/tier.props", "App/App.csproj"]));

        AssertJoinsBesideTheProjectFile(change, widened, "ENG/Tier.props");
        Assert.False(widened.Lines.IsChanged("eng/tier.props"));
    }

    // On Windows and macOS an untracked import already in the change under another case keeps that entry, not a second.
    [Fact]
    public void AnUntrackedImportInTheChangeUnderAnotherCase_KeepsItsEntry_OnWindowsAndMacOS()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), "Linux file systems are case-sensitive");
        string import = WriteInRepo("eng/tier.props");
        ChangedFileLines existing = new(WholeFile: false, [new ChangedLineRange(2, 2)]);
        WorkingTreeChange change = Change(("Eng/Tier.props", existing));

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Evidence([import]), Tracked([]), _repo);

        Assert.Same(change, widened);
        Assert.Same(existing, Assert.Single(widened.Lines.Files).Value);
    }

    // On Linux the same pair is two files: the import joins beside the other spelling.
    [Fact]
    public void AnUntrackedImportInTheChangeUnderAnotherCase_JoinsAsAnotherFile_OnLinux()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Windows and macOS file systems are case-insensitive");
        string import = WriteInRepo("eng/tier.props");
        ChangedFileLines existing = new(WholeFile: false, [new ChangedLineRange(2, 2)]);
        WorkingTreeChange change = Change(("Eng/Tier.props", existing));

        WorkingTreeChange widened = ProfileImportedChange.Widen(change, Evidence([import]), Tracked([]), _repo);

        Assert.Equal(2, widened.Lines.Files.Count);
        Assert.Same(existing, widened.Lines.Files["Eng/Tier.props"]);
        Assert.True(widened.Lines.IsWholeFile("eng/tier.props"));
    }

    private static ChangedFileLines Gitlink() => new(WholeFile: false, [new ChangedLineRange(1, 1)]) { IsGitlink = true };

    // The restore file and a fresh import, under a project whose record names MSBuildProjectDirectory and
    // BaseIntermediateOutputPath=obj/: the restore file stays out as build output, the fresh import joins.
    private void AssertRestoreImportStaysOut(TrackedFiles tracked)
    {
        string restored = WriteInRepo(RestoreProps);
        string fresh = WriteInRepo("eng/tier.props");
        Dictionary<string, string> properties = new(StringComparer.Ordinal)
        {
            ["MSBuildProjectDirectory"] = Absolute("App"),
            ["BaseIntermediateOutputPath"] = "obj/",
        };
        BuildEvidence evidence = Record([Project(Absolute("App/App.csproj"), "net10.0", [], properties, imports: [SdkImport, restored, fresh])]);

        WorkingTreeChange widened = ProfileImportedChange.Widen(ProjectFileChange(), evidence, tracked, _repo);

        Assert.False(widened.Lines.IsChanged(RestoreProps));
        Assert.True(widened.Lines.IsWholeFile("eng/tier.props"));
        Assert.Equal(2, widened.Lines.Files.Count);
    }

    // The default change (the project file, line 1) widened by these imports of App/App.csproj.
    private (WorkingTreeChange Change, WorkingTreeChange Widened) WidenProjectChange(string[] imports, TrackedFiles tracked)
    {
        WorkingTreeChange change = ProjectFileChange();
        return (change, ProfileImportedChange.Widen(change, Evidence(imports), tracked, _repo));
    }

    private static void AssertStaysOut((WorkingTreeChange Change, WorkingTreeChange Widened) result, string relative)
    {
        Assert.Same(result.Change, result.Widened);
        Assert.False(result.Widened.Lines.IsChanged(relative));
    }

    private static void AssertJoinsBesideTheProjectFile(WorkingTreeChange change, WorkingTreeChange widened, string relative)
    {
        Assert.NotSame(change, widened);
        Assert.True(widened.Lines.IsWholeFile(relative));
        Assert.Equal(2, widened.Lines.Files.Count);
    }

    private static void AssertSingleWholeFile(WorkingTreeChange widened, string key)
    {
        KeyValuePair<string, ChangedFileLines> entry = Assert.Single(widened.Lines.Files);
        Assert.Equal(key, entry.Key);
        Assert.True(entry.Value.WholeFile);
    }

    private static WorkingTreeChange ProjectFileChange() => Change(("App/App.csproj", Ranges(1, 1)));

    private string Absolute(string relative) => Path.Combine(_repo, relative.Replace('/', Path.DirectorySeparatorChar));

    private string WriteInRepo(string relative)
    {
        string full = Absolute(relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "<Project>\n  <PropertyGroup>\n    <RunAnalyzers>false</RunAnalyzers>\n  </PropertyGroup>\n</Project>\n");
        return full;
    }

    private TrackedFiles Tracked(string[] tracked, string[]? ignored = null)
    {
        HashSet<string> ignoredSet = [with(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)];
        foreach (string path in ignored ?? [])
        {
            _ = ignoredSet.Add(path);
        }

        return TrackedFiles.FromGitOutput(string.Join('\0', tracked), _repo, ignoredSet);
    }

    private BuildEvidence Evidence(string[] imports) =>
        Record([Project(Absolute("App/App.csproj"), "net10.0", [], imports: [SdkImport, .. imports])]);

    private static ChangedFileLines Ranges(int start, int end) => new(WholeFile: false, [new ChangedLineRange(start, end)]);

    private static WorkingTreeChange Change(params (string Path, ChangedFileLines Lines)[] files)
    {
        Dictionary<string, ChangedFileLines> map = [with(StringComparer.Ordinal)];
        foreach ((string path, ChangedFileLines lines) in files)
        {
            map[path] = lines;
        }

        return new WorkingTreeChange("origin/master", "0123456789abcdef", new ChangedLines(map, NoRepositoryRoot.Value));
    }
}
