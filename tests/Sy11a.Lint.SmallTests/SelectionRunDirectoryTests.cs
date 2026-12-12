using Sy11a.Gate.Affected;
using Sy11a.Gate.FileTree;
using Sy11a.Lint.Cli;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The per-run selection directory of an affected run (#499): <c>&lt;base&gt;/artifacts/sy11a-lint/&lt;run-id&gt;</c>, its self-ignoring
/// .gitignore, the pruning of stale run directories of killed runs, the refusals of a layout that is not the repository's own, and the
/// link refusals of the shared link-safe write (#880) every write into the tree goes through — with the reads around that write (the
/// #880 review): a dangling .gitignore link, a file or directory the run cannot read, all refusing or landing without a crash. Real
/// directories under a temp folder; the symbolic-link and file-mode tests need an OS that allows them (Linux).
/// </summary>
public sealed class SelectionRunDirectoryTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-rundir-").FullName;

    private string Repo => Path.Combine(_root, "repo");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Create_MakesTheRunDirectoryUnderArtifactsAndReturnsItsFullPath()
    {
        string baseDirectory = Directory.CreateDirectory(Path.Combine(Repo, "src")).FullName;
        string runId = Guid.NewGuid().ToString("N");

        (string runDirectory, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(baseDirectory, runId, _now, Repo);

        Assert.Null(refusal);
        Assert.Equal(Path.Combine(baseDirectory, "artifacts", "sy11a-lint", runId), runDirectory);
        Assert.True(Directory.Exists(runDirectory));
    }

    [Fact]
    public void Create_WritesAGitIgnoreOfExactlyAStarAndANewline()
    {
        string runId = Guid.NewGuid().ToString("N");

        Assert.Null(SelectionRunDirectory.Create(Repo, runId, _now, Repo).Refusal);

        Assert.Equal("*\n", File.ReadAllText(Path.Combine(Repo, "artifacts", "sy11a-lint", ".gitignore")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("*")]
    [InlineData("*\r\n")]
    [InlineData("!keep\n")]
    public void Create_RewritesAGitIgnoreThatIsNotExactlyTheExpectedContent(string existing)
    {
        string lint = Directory.CreateDirectory(Path.Combine(Repo, "artifacts", "sy11a-lint")).FullName;
        string gitIgnore = Path.Combine(lint, ".gitignore");
        File.WriteAllText(gitIgnore, existing);

        Assert.Null(SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo).Refusal);

        Assert.Equal("*\n", File.ReadAllText(gitIgnore));
    }

    [Fact]
    public void Create_LeavesAnUnchangedGitIgnoreUntouched()
    {
        string lint = Directory.CreateDirectory(Path.Combine(Repo, "artifacts", "sy11a-lint")).FullName;
        string gitIgnore = Path.Combine(lint, ".gitignore");
        File.WriteAllText(gitIgnore, "*\n");
        DateTime marker = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(gitIgnore, marker);

        Assert.Null(SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo).Refusal);

        Assert.Equal(marker, File.GetLastWriteTimeUtc(gitIgnore));
    }

    // The #880 review: the read-back of the unchanged test is one of the
    // reads around the shared write — a .gitignore the run cannot read is
    // not an unchanged one, and the shared write decides over the path.
    // Here it lands: the rename needs the directory, not the file, so the
    // run is neither refused nor crashed over it.
    [Fact]
    public void Create_ForAGitIgnoreTheRunCannotRead_RewritesItThroughTheSharedWrite()
    {
        SkipUnlessModesCanDeny();
        string lint = LintDirectory();
        string gitIgnore = Path.Combine(lint, ".gitignore");
        File.WriteAllText(gitIgnore, "not the line\n");
        SetMode(gitIgnore, UnixFileMode.None);

        Assert.Null(SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo).Refusal);

        Assert.Equal("*\n", File.ReadAllText(gitIgnore));
    }

    [Fact]
    public void Create_PrunesAStaleRunDirectoryOfAKilledRun()
    {
        string stale = RunDirectory(Guid.NewGuid().ToString("N"), age: TimeSpan.FromHours(25));

        Assert.Null(SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo).Refusal);

        Assert.False(Directory.Exists(stale));
    }

    [Fact]
    public void PruneStale_DeletesOnlyRunIdNamedDirectoriesOlderThan24Hours()
    {
        string old = RunDirectory(Guid.NewGuid().ToString("N"), age: TimeSpan.FromHours(24) + TimeSpan.FromMinutes(1));
        File.WriteAllText(Path.Combine(old, "selection.slnf"), "{}");
        Directory.SetLastWriteTimeUtc(old, _now.UtcDateTime - TimeSpan.FromHours(24) - TimeSpan.FromMinutes(1));
        string young = RunDirectory(Guid.NewGuid().ToString("N"), age: TimeSpan.FromHours(23));
        string boundary = RunDirectory(Guid.NewGuid().ToString("N"), age: TimeSpan.FromHours(24));
        string lint = LintDirectory();

        SelectionRunDirectory.PruneStale(lint, currentRunId: "unrelated", _now);

        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(young));
        Assert.True(Directory.Exists(boundary));
    }

    [Theory]
    [InlineData("notes")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef0")]
    [InlineData("0123456789abcdef-0123456789abcdef")]
    [InlineData("0123456789ABCDEG0123456789abcdef")]
    [InlineData("01234567-89ab-cdef-0123-456789abcdef")]
    [InlineData("tmp.0123456789abcdef0123456789abcdef")]
    public void PruneStale_NeverDeletesADirectoryWhoseNameIsNotARunId(string name)
    {
        string other = RunDirectory(name, age: TimeSpan.FromDays(30));
        File.WriteAllText(Path.Combine(other, "keep.txt"), "x");

        SelectionRunDirectory.PruneStale(LintDirectory(), currentRunId: "unrelated", _now);

        Assert.True(File.Exists(Path.Combine(other, "keep.txt")));
    }

    [Fact]
    public void PruneStale_NeverDeletesFiles_EvenWithARunIdName()
    {
        string lint = LintDirectory();
        string runIdNamedFile = Path.Combine(lint, Guid.NewGuid().ToString("N"));
        string plainFile = Path.Combine(lint, "old.log");
        File.WriteAllText(runIdNamedFile, "x");
        File.WriteAllText(plainFile, "x");
        File.WriteAllText(Path.Combine(lint, ".gitignore"), "*\n");
        DateTime ancient = _now.UtcDateTime.AddDays(-30);
        foreach (string file in new[] { runIdNamedFile, plainFile, Path.Combine(lint, ".gitignore") })
        {
            File.SetLastWriteTimeUtc(file, ancient);
        }

        SelectionRunDirectory.PruneStale(lint, currentRunId: "unrelated", _now);

        Assert.True(File.Exists(runIdNamedFile));
        Assert.True(File.Exists(plainFile));
        Assert.True(File.Exists(Path.Combine(lint, ".gitignore")));
    }

    [Fact]
    public void PruneStale_NeverDeletesTheCurrentRunDirectory_EvenWhenOld()
    {
        string runId = Guid.NewGuid().ToString("N");
        string current = RunDirectory(runId, age: TimeSpan.FromDays(3));

        SelectionRunDirectory.PruneStale(LintDirectory(), runId, _now);

        Assert.True(Directory.Exists(current));
    }

    [Fact]
    public void PruneStale_WithoutALintDirectory_DoesNothing()
    {
        string missing = Path.Combine(Repo, "artifacts", "sy11a-lint");

        SelectionRunDirectory.PruneStale(missing, currentRunId: "unrelated", _now);

        Assert.False(Directory.Exists(missing));
    }

    // The #880 review: the enumeration of the siblings is one of the reads
    // around the shared write — a lint directory the run cannot list ends
    // the prune, not the run: the stale sibling stays for a later run that
    // can list it, and nothing throws out of the step.
    [Fact]
    public void PruneStale_ForALintDirectoryItCannotList_DeletesNothingInsteadOfThrowing()
    {
        SkipUnlessModesCanDeny();
        string lint = LintDirectory();
        string stale = RunDirectory(Guid.NewGuid().ToString("N"), age: TimeSpan.FromDays(3));
        SetMode(lint, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            SelectionRunDirectory.PruneStale(lint, currentRunId: "unrelated", _now);
        }
        finally
        {
            AllowListing(lint);
        }

        Assert.True(Directory.Exists(stale));
    }

    [Fact]
    public void PruneStale_KeepsASymlinkedRunIdDirectoryAndItsTarget()
    {
        RequireSymbolicLinks();
        string lint = LintDirectory();
        string target = Directory.CreateDirectory(Path.Combine(_root, "outside-target")).FullName;
        string precious = Path.Combine(target, "precious.txt");
        File.WriteAllText(precious, "x");
        string link = Path.Combine(lint, Guid.NewGuid().ToString("N"));
        _ = Directory.CreateSymbolicLink(link, target);
        Directory.SetLastWriteTimeUtc(link, _now.UtcDateTime.AddDays(-30));

        SelectionRunDirectory.PruneStale(lint, currentRunId: "unrelated", _now);

        Assert.NotNull(new DirectoryInfo(link).LinkTarget);
        Assert.True(Directory.Exists(link));
        Assert.True(File.Exists(precious));
    }

    [Theory]
    [InlineData("Directory.Solution.props")]
    [InlineData("Directory.Solution.targets")]
    [InlineData("NuGet.config")]
    [InlineData("global.json")]
    public void FindForeignChainFile_InArtifacts_IsRefusedWithThePathAndTheBase(string name)
    {
        string artifacts = Directory.CreateDirectory(Path.Combine(Repo, "artifacts")).FullName;
        string file = Path.Combine(artifacts, name);
        File.WriteAllText(file, "x");

        string? message = SelectionRunDirectory.FindForeignChainFile(Repo);

        Assert.NotNull(message);
        Assert.Contains(file, message, StringComparison.Ordinal);
        Assert.Contains(Repo, message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Directory.Solution.props")]
    [InlineData("Directory.Solution.targets")]
    [InlineData("NuGet.config")]
    [InlineData("global.json")]
    public void FindForeignChainFile_InTheLintDirectory_IsRefused(string name)
    {
        string file = Path.Combine(LintDirectory(), name);
        File.WriteAllText(file, "x");

        string? message = SelectionRunDirectory.FindForeignChainFile(Repo);

        Assert.NotNull(message);
        Assert.Contains(file, message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("directory.solution.props")]
    [InlineData("DIRECTORY.SOLUTION.TARGETS")]
    [InlineData("nuget.config")]
    [InlineData("NUGET.CONFIG")]
    [InlineData("NuGet.Config")]
    [InlineData("GLOBAL.JSON")]
    public void FindForeignChainFile_MatchesTheNameIgnoringCase(string name)
    {
        string file = Path.Combine(Directory.CreateDirectory(Path.Combine(Repo, "artifacts")).FullName, name);
        File.WriteAllText(file, "x");

        string? message = SelectionRunDirectory.FindForeignChainFile(Repo);

        Assert.NotNull(message);
        Assert.Contains(file, message, StringComparison.Ordinal);
    }

    [Fact]
    public void FindForeignChainFile_OnACleanLayout_IsNull()
    {
        _ = LintDirectory();
        File.WriteAllText(Path.Combine(Repo, "artifacts", "readme.txt"), "x");
        File.WriteAllText(Path.Combine(Repo, "artifacts", "sy11a-lint", ".gitignore"), "*\n");

        Assert.Null(SelectionRunDirectory.FindForeignChainFile(Repo));
    }

    // The #880 review: the enumeration of the probe is one of the reads
    // around the shared write — an artifacts directory the run cannot read
    // fails closed, the refusal and not a silent pass: a NuGet.config the
    // enumeration never saw would be read by the build all the same, and
    // before the fix this threw out of Prepare (a crash, not a report).
    [Fact]
    public void FindForeignChainFile_ForADirectoryItCannotRead_FailsClosedAsTheRefusal()
    {
        SkipUnlessModesCanDeny();
        string artifacts = Directory.CreateDirectory(Path.Combine(Repo, "artifacts")).FullName;
        SetMode(artifacts, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            string? message = SelectionRunDirectory.FindForeignChainFile(Repo);

            Assert.NotNull(message);
            Assert.Contains(artifacts, message, StringComparison.Ordinal);
            Assert.Contains("cannot be read", message, StringComparison.Ordinal);
        }
        finally
        {
            AllowListing(artifacts);
        }
    }

    [Fact]
    public void FindForeignChainFile_WithoutArtifacts_IsNull()
    {
        _ = Directory.CreateDirectory(Repo);

        Assert.Null(SelectionRunDirectory.FindForeignChainFile(Repo));
    }

    [Theory]
    [InlineData("Directory.Solution.props")]
    [InlineData("Directory.Solution.targets")]
    [InlineData("NuGet.config")]
    public void FindForeignChainFile_InTheBaseItself_IsNotRefused(string name)
    {
        _ = Directory.CreateDirectory(Repo);
        File.WriteAllText(Path.Combine(Repo, name), "x");

        Assert.Null(SelectionRunDirectory.FindForeignChainFile(Repo));
    }

    [Fact]
    public void FindForeignChainFile_InARunDirectory_IsNotRefused()
    {
        string run = RunDirectory(Guid.NewGuid().ToString("N"), age: TimeSpan.Zero);
        File.WriteAllText(Path.Combine(run, "NuGet.config"), "x");

        Assert.Null(SelectionRunDirectory.FindForeignChainFile(Repo));
    }

    [Fact]
    public void FindUnsafeLayout_ForABaseInsideTheRepository_IsNull()
    {
        string baseDirectory = Directory.CreateDirectory(Path.Combine(Repo, "src", "App")).FullName;

        Assert.Null(SelectionRunDirectory.FindUnsafeLayout(baseDirectory, Repo));
    }

    [Fact]
    public void FindUnsafeLayout_ForABaseEqualToTheRepositoryRoot_IsNull()
    {
        _ = Directory.CreateDirectory(Repo);

        Assert.Null(SelectionRunDirectory.FindUnsafeLayout(Repo, Repo));
    }

    [Fact]
    public void FindUnsafeLayout_ForABaseOutsideTheRepository_IsRefusedAndNamesBoth()
    {
        _ = Directory.CreateDirectory(Repo);
        string outside = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;

        string? message = SelectionRunDirectory.FindUnsafeLayout(outside, Repo);

        Assert.NotNull(message);
        Assert.Contains(outside, message, StringComparison.Ordinal);
        Assert.Contains(Repo, message, StringComparison.Ordinal);
        Assert.Contains("outside the repository", message, StringComparison.Ordinal);
    }

    [Fact]
    public void FindUnsafeLayout_ForASiblingDirectorySharingTheRootNamePrefix_IsRefused()
    {
        _ = Directory.CreateDirectory(Repo);
        string sibling = Directory.CreateDirectory(Repo + "-other").FullName;

        Assert.NotNull(SelectionRunDirectory.FindUnsafeLayout(sibling, Repo));
    }

    [Fact]
    public void FindUnsafeLayout_ForABaseThatIsASymlinkOutOfTheRepository_IsRefused()
    {
        RequireSymbolicLinks();
        _ = Directory.CreateDirectory(Repo);
        string outside = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        string link = Path.Combine(Repo, "linked");
        _ = Directory.CreateSymbolicLink(link, outside);

        Assert.NotNull(SelectionRunDirectory.FindUnsafeLayout(link, Repo));
    }

    [Fact]
    public void FindUnsafeLayout_ForARepositoryRootReachedThroughASymlink_IsNotRefused()
    {
        RequireSymbolicLinks();
        string real = Directory.CreateDirectory(Path.Combine(Repo, "src")).FullName;
        string rootLink = Path.Combine(_root, "repo-link");
        _ = Directory.CreateSymbolicLink(rootLink, Repo);

        Assert.Null(SelectionRunDirectory.FindUnsafeLayout(real, rootLink));
        Assert.Null(SelectionRunDirectory.FindUnsafeLayout(Path.Combine(rootLink, "src"), Repo));
        Assert.Null(SelectionRunDirectory.FindUnsafeLayout(Path.Combine(rootLink, "src"), rootLink));
        Assert.Null(SelectionRunDirectory.FindUnsafeLayout(rootLink, rootLink));
    }

    // #880: the links on the run's way are refused by the shared link-safe
    // write, with the one wording of every gate — no guard of the run's own
    // remains —, and nothing is created through them.
    [Theory]
    [InlineData("artifacts")]
    [InlineData("artifacts/sy11a-lint")]
    public void Create_ForASymlinkedSegmentOfTheRunPath_IsRefusedWithTheSharedWording(string linked)
    {
        RequireSymbolicLinks();
        _ = Directory.CreateDirectory(Repo);
        string outside = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        string link = Path.Combine(Repo, linked.Replace('/', Path.DirectorySeparatorChar));
        _ = Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        _ = Directory.CreateSymbolicLink(link, outside);
        string runId = Guid.NewGuid().ToString("N");

        (string _, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(Repo, runId, _now, Repo);

        Assert.NotNull(refusal);
        Assert.Equal($"{link} is a symbolic link; the report would leave the repository through it", refusal.Message);
        Assert.False(Directory.Exists(Path.Combine(outside, "sy11a-lint", runId)));
    }

    [Fact]
    public void Create_ForADanglingSymlinkOnTheRunPath_IsRefusedWithTheSharedWording()
    {
        RequireSymbolicLinks();
        _ = Directory.CreateDirectory(Repo);
        string artifacts = Path.Combine(Repo, "artifacts");
        _ = Directory.CreateSymbolicLink(artifacts, Path.Combine(_root, "does-not-exist"));

        (string _, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo);

        Assert.NotNull(refusal);
        Assert.Equal($"{artifacts} is a symbolic link; the report would leave the repository through it", refusal.Message);
    }

    [Fact]
    public void Create_ForASymlinkedGitIgnore_IsRefusedWithTheSharedWordingAndTheVictimIsUntouched()
    {
        RequireSymbolicLinks();
        string lint = LintDirectory();
        string victim = Path.Combine(_root, "victim.txt");
        File.WriteAllText(victim, "keep");
        string gitIgnore = Path.Combine(lint, ".gitignore");
        _ = File.CreateSymbolicLink(gitIgnore, victim);

        (string _, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo);

        Assert.NotNull(refusal);
        Assert.Equal($"{gitIgnore} is a symbolic link; the report would leave the repository through it", refusal.Message);
        Assert.Equal("keep", File.ReadAllText(victim));
    }

    // The #880 review's red row: a dangling .gitignore link is there for
    // File.Exists (the runtime answers from the link entry), so the
    // read-back of the unchanged test throws — before the fix that escaped
    // Prepare as an exception (CheckCommand catches only AffectedException
    // there: a crash, and the deleting finally never sees the tuple, so the
    // run directory leaks). Now the read-back hands the path to the shared
    // write, whose walk refuses the dangling link, and Prepare answers with
    // the one-line reason of the link kinds (#880 review, item 4), the run
    // directory path comes back for the caller's delete, and the link is
    // left as it stood.
    [Fact]
    public void Prepare_ForADanglingGitIgnoreLink_IsRefusedWithTheOneLineReason_AndNothingIsLeftAfterDelete()
    {
        RequireSymbolicLinks();
        string lint = LintDirectory();
        string gitIgnore = Path.Combine(lint, ".gitignore");
        _ = File.CreateSymbolicLink(gitIgnore, Path.Combine(_root, "does-not-exist"));

        (string? runDirectory, string? selectionPath, string? selectionHash, string? refusal) =
            SelectionRunDirectory.Prepare(Repo, Repo, Path.Combine(Repo, "All.slnx"), Path.Combine(Repo, "All.slnx"), []);

        Assert.NotNull(refusal);
        Assert.Equal($"a symbolic link stands on the report path inside the repository: {gitIgnore}", refusal);
        Assert.Null(selectionPath);
        Assert.Null(selectionHash);
        Assert.NotNull(runDirectory);
        Assert.True(Directory.Exists(runDirectory));

        SelectionRunDirectory.Delete(runDirectory);

        Assert.False(Directory.Exists(runDirectory));
        Assert.True(Directory.Exists(lint));
        Assert.NotNull(new FileInfo(gitIgnore).LinkTarget);
    }

    [Fact]
    public void FindRefusal_ReturnsTheLayoutProblemBeforeTheChainFileProblem()
    {
        string outside = Directory.CreateDirectory(Path.Combine(_root, "elsewhere", "artifacts")).FullName;
        File.WriteAllText(Path.Combine(outside, "NuGet.config"), "x");
        _ = Directory.CreateDirectory(Repo);

        string? message = SelectionRunDirectory.FindRefusal(Path.GetDirectoryName(outside)!, Repo);

        Assert.NotNull(message);
        Assert.Contains("outside the repository", message, StringComparison.Ordinal);
    }

    [Fact]
    public void FindRefusal_ReturnsTheChainFileProblemWhenTheLayoutIsSafe()
    {
        string artifacts = Directory.CreateDirectory(Path.Combine(Repo, "artifacts")).FullName;
        string file = Path.Combine(artifacts, "Directory.Solution.props");
        File.WriteAllText(file, "x");

        string? message = SelectionRunDirectory.FindRefusal(Repo, Repo);

        Assert.NotNull(message);
        Assert.Contains(file, message, StringComparison.Ordinal);
    }

    [Fact]
    public void FindRefusal_OnACleanLayout_IsNull()
    {
        _ = Directory.CreateDirectory(Repo);

        Assert.Null(SelectionRunDirectory.FindRefusal(Repo, Repo));
    }

    [Fact]
    public void Hash_IsTheLowercaseSha256OfTheFileBytesAndNullForAMissingFile()
    {
        string file = Path.Combine(_root, "selection.slnf");
        File.WriteAllBytes(file, "abc"u8.ToArray());

        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", SelectionRunDirectory.Hash(file));
        Assert.Null(SelectionRunDirectory.Hash(Path.Combine(_root, "missing.slnf")));
    }

    [Fact]
    public void Delete_RemovesTheRunDirectoryWithItsContent_AndToleratesAMissingOne()
    {
        string run = RunDirectory(Guid.NewGuid().ToString("N"), age: TimeSpan.Zero);
        File.WriteAllText(Path.Combine(run, "selection.slnf"), "{}");

        SelectionRunDirectory.Delete(run);
        SelectionRunDirectory.Delete(run);

        Assert.False(Directory.Exists(run));
    }

    [Fact]
    public void RunDirectoryPath_IsTheFullPathUnderTheLintDirectory_AndCreatesNothing()
    {
        string baseDirectory = Path.Combine(Repo, "src");
        string runId = Guid.NewGuid().ToString("N");

        string path = SelectionRunDirectory.RunDirectoryPath(baseDirectory, runId);

        Assert.Equal(Path.Combine(baseDirectory, "artifacts", "sy11a-lint", runId), path);
        Assert.True(Path.IsPathFullyQualified(path));
        Assert.False(Directory.Exists(Path.Combine(baseDirectory, "artifacts")));
    }

    [Fact]
    public void RunDirectoryPath_NormalisesARelativeSegment()
    {
        string path = SelectionRunDirectory.RunDirectoryPath(Path.Combine(Repo, "src", ".."), "abc");

        Assert.Equal(Path.Combine(Repo, "artifacts", "sy11a-lint", "abc"), path);
    }

    [Fact]
    public void LintDirectory_IsArtifactsSy11aLintUnderTheBase() =>
        Assert.Equal(Path.Combine(Repo, "artifacts", "sy11a-lint"), SelectionRunDirectory.LintDirectory(Repo));

    [Fact]
    public void Prepare_OnACleanLayout_ReturnsTheRunDirectoryTheSelectionAndItsHash()
    {
        string project = Path.Combine(Directory.CreateDirectory(Path.Combine(Repo, "src", "App")).FullName, "App.csproj");
        File.WriteAllText(project, "<Project />");
        string baseDirectory = Path.GetDirectoryName(project)!;
        SelectedProject[] selected = [new SelectedProject("App", project, SelectionReason.Changed, Via: null)];

        (string? runDirectory, string? selectionPath, string? selectionHash, string? refusal) =
            SelectionRunDirectory.Prepare(baseDirectory, Repo, project, project, selected);

        Assert.Null(refusal);
        Assert.NotNull(runDirectory);
        Assert.Equal(SelectionRunDirectory.LintDirectory(baseDirectory), Path.GetDirectoryName(runDirectory));
        Assert.True(Guid.TryParseExact(Path.GetFileName(runDirectory), "N", out _));
        Assert.True(Directory.Exists(runDirectory));
        Assert.NotNull(selectionPath);
        Assert.Equal(runDirectory, Path.GetDirectoryName(selectionPath));
        Assert.True(File.Exists(selectionPath));
        Assert.Equal(SelectionRunDirectory.Hash(selectionPath), selectionHash);
        Assert.NotNull(selectionHash);
        Assert.True(File.Exists(Path.Combine(SelectionRunDirectory.LintDirectory(baseDirectory), ".gitignore")));
    }

    [Fact]
    public void Prepare_OnARefusal_CreatesNothingAndReturnsNoRunDirectory()
    {
        _ = Directory.CreateDirectory(Path.Combine(Repo, "artifacts"));
        File.WriteAllText(Path.Combine(Repo, "artifacts", "Directory.Solution.props"), "x");

        (string? runDirectory, string? selectionPath, string? selectionHash, string? refusal) =
            SelectionRunDirectory.Prepare(Repo, Repo, Path.Combine(Repo, "All.slnx"), Path.Combine(Repo, "All.slnx"), []);

        Assert.NotNull(refusal);
        Assert.Contains("Directory.Solution.props", refusal, StringComparison.Ordinal);
        Assert.Null(runDirectory);
        Assert.Null(selectionPath);
        Assert.Null(selectionHash);
        Assert.False(Directory.Exists(SelectionRunDirectory.LintDirectory(Repo)));
    }

    // #880: a workspace step the shared link-safe write refuses — a FILE
    // named `artifacts` where the folder belongs — is the refusal of every
    // gate, one line naming the segment; the run directory path still comes
    // back, and nothing is left after the caller's delete.
    [Fact]
    public void Prepare_OnARefusedWorkspaceStep_IsARefusalWithTheRunDirectoryPath_AndNothingIsLeftAfterDelete()
    {
        _ = Directory.CreateDirectory(Repo);
        string artifacts = Path.Combine(Repo, "artifacts");
        File.WriteAllText(artifacts, "a file where the folder belongs");

        (string? runDirectory, string? selectionPath, string? selectionHash, string? refusal) =
            SelectionRunDirectory.Prepare(Repo, Repo, Path.Combine(Repo, "All.slnx"), Path.Combine(Repo, "All.slnx"), []);

        Assert.NotNull(refusal);
        Assert.Contains(artifacts, refusal, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', refusal);
        Assert.Null(selectionPath);
        Assert.Null(selectionHash);
        Assert.NotNull(runDirectory);
        Assert.StartsWith(SelectionRunDirectory.LintDirectory(Repo), runDirectory, StringComparison.Ordinal);

        SelectionRunDirectory.Delete(runDirectory);

        Assert.False(Directory.Exists(runDirectory));
        Assert.True(File.Exists(artifacts));
        Assert.Equal("a file where the folder belongs", File.ReadAllText(artifacts));
    }

    [Fact]
    public void Create_ForAGitIgnoreWithOneName_IsNotRefusedAsAHardLink()
    {
        string lint = LintDirectory();
        File.WriteAllText(Path.Combine(lint, ".gitignore"), "*\n");

        (string _, TreeWriteRefusal? refusal) = SelectionRunDirectory.Create(Repo, Guid.NewGuid().ToString("N"), _now, Repo);

        Assert.Null(refusal);
    }

    // #601: Prepare takes the parent solution the caller resolved; the
    // filter is not opened again, so a filter that vanished after the base
    // check is no AffectedException out of Prepare and no leaked run directory.
    [Fact]
    public void Prepare_ForASlnfTarget_DoesNotReadTheFilterAgain()
    {
        string filters = Directory.CreateDirectory(Path.Combine(Repo, "filters")).FullName;
        string filter = Path.Combine(filters, "Some.slnf");
        File.WriteAllText(filter, """{ "solution": { "path": "../All.slnx", "projects": [] } }""");
        string parent = SelectionFile.ParentSolutionOf(filter);
        string baseDirectory = SelectionFile.BaseDirectoryOf(parent);
        File.Delete(filter);

        (string? runDirectory, string? selectionPath, string? _, string? refusal) =
            SelectionRunDirectory.Prepare(baseDirectory, Repo, filter, parent, []);

        Assert.Null(refusal);
        Assert.NotNull(runDirectory);
        using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(selectionPath!));
        Assert.Equal(parent.Replace('\\', '/'), doc.RootElement.GetProperty("solution").GetProperty("path").GetString());
        SelectionRunDirectory.Delete(runDirectory);
    }

    private string LintDirectory() => Directory.CreateDirectory(Path.Combine(Repo, "artifacts", "sy11a-lint")).FullName;

    // A directory under artifacts/sy11a-lint whose last write time is `age` before the fixed clock of the tests.
    private string RunDirectory(string name, TimeSpan age)
    {
        string directory = Directory.CreateDirectory(Path.Combine(LintDirectory(), name)).FullName;
        Directory.SetLastWriteTimeUtc(directory, _now.UtcDateTime - age);
        return directory;
    }

    private static void RequireSymbolicLinks() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Creating symbolic links needs Linux (Windows needs a privilege).");

    // The honest plant for the reads the #880 review guards: a directory
    // the run can enter and write in but not list (the state where the run's
    // own steps land and the enumerations throw). Skipped where file modes
    // cannot deny the owner (Windows, a privileged user), the same guard the
    // Gate's tree-write tests use; the Windows check inside SetMode is the
    // platform guard the analyzer needs.
    private static void SkipUnlessModesCanDeny() =>
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "file modes do not deny the owner here (Windows or a privileged user)");

    private static void SetMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.SetUnixFileMode(path, mode);
    }

    private static void AllowListing(string directory) =>
        SetMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

    // _root/a and _root/b link to each other; the repository root is a real directory.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FindUnsafeLayout_ForABaseOrARepositoryInALinkCycle_IsRefusedAsUnresolvable(bool cycleIsTheBase)
    {
        RequireSymbolicLinks();
        _ = Directory.CreateDirectory(Repo);
        _ = LinkCycle.In(_root);
        string cyclic = Path.Combine(_root, "a", "sel");

        string? message = cycleIsTheBase
            ? SelectionRunDirectory.FindUnsafeLayout(cyclic, Repo)
            : SelectionRunDirectory.FindUnsafeLayout(Repo, cyclic);

        Assert.NotNull(message);
        Assert.Contains("cannot be resolved", message, StringComparison.Ordinal);
    }
}
