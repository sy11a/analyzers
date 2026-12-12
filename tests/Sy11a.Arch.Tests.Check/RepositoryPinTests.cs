using System.Runtime.Versioning;
using Microsoft.CodeAnalysis;
using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The repository pin (#1419): <see cref="RepositoryPinFiles"/> lists what the pin holds (in git the entries git sees in the
/// working tree, tracked plus untracked and not ignored, links to directories, dangling links and nested repositories
/// included, a gitlink refused; outside git a walk that skips .git, bin and obj and never follows a link), and
/// <see cref="RepositoryPin"/> holds a load batch to it: a failed batch passes through, an unchanged tree returns the batch,
/// a changed entry is SY-SANDBOX naming the first changed path in ordinal order, neutralised. The listing runs git, a process,
/// so the rows are not small ones; the pin and the check are called directly, with no load. Linux only (decision 0009).
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class RepositoryPinTests : IDisposable
{
    private static readonly LoadBatchOutcome _ok = new(Failure: null, Loaded: []);

    private readonly TempDirectory _temp = new();

    private readonly TempDirectory _outside = new();

    public void Dispose()
    {
        _temp.Dispose();
        _outside.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Root => _temp.Path;

    private static void SkipUnlessLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the pin reads the kind through Linux's libc stat (decision 0009)");

    // `tool` (git, ln, mkfifo) on `arguments` in `directory`, asserted to exit with 0.
    private static async Task ToolAsync(string tool, string directory, params string[] arguments)
    {
        CommandRun run = await CommandRunner.RunAsync(tool, arguments, directory, CommandRunner.NoEnvironment, Token);
        Assert.True(run.ExitCode is 0, tool + " " + string.Join(' ', arguments) + Environment.NewLine + run.Describe());
    }

    private async Task<string> GitOutputAsync(params string[] arguments)
    {
        CommandRun run = await CommandRunner.RunAsync("git", arguments, Root, CommandRunner.NoEnvironment, Token);
        Assert.True(run.ExitCode is 0, "git " + string.Join(' ', arguments) + Environment.NewLine + run.Describe());
        return run.Output.Trim();
    }

    // Writes each file of the table under the root.
    private void Files(params (string Path, string Content)[] files)
    {
        foreach ((string path, string content) in files)
        {
            _ = _temp.WriteFile(path, content);
        }
    }

    // Writes the files, then git init and everything written so far committed.
    private async Task CommittedAsync(params (string Path, string Content)[] files)
    {
        Files(files);
        await ToolAsync("git", Root, "init", "-q");
        await ReportFixtures.CommitAllAsync(_temp, "fixture", Token);
    }

    // A committed repository whose tracked link `lnk` points at the directory `real`, pinned.
    private async Task<RepositoryPin> PinnedDirectoryLinkAsync()
    {
        Files(("real/f.txt", "same\n"));
        _ = Directory.CreateSymbolicLink(_temp.Combine("lnk"), "real");
        await CommittedAsync();
        Assert.Contains("lnk", await ListedAsync(), StringComparer.Ordinal);
        return await RepositoryPin.TakeAsync(Root, Token);
    }

    private async Task<IReadOnlyList<string>> ListedAsync()
    {
        (IReadOnlyList<string> paths, string? refusal) = await RepositoryPinFiles.ListAsync(Root, Token);
        Assert.Null(refusal);
        return [.. paths.Order(StringComparer.Ordinal)];
    }

    // A batch the check let through: no failure, and the (empty) loaded list as it came in.
    private static void AssertPassed(LoadBatchOutcome outcome)
    {
        Assert.Null(outcome.Failure);
        Assert.Empty(outcome.Loaded);
    }

    // A pin of the root that could not be taken: SY-SANDBOX, the "cannot be pinned" words and `words`.
    private async Task AssertPinRefusedAsync(string words)
    {
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);
        LoadOutcome.Failed failure = Assert.IsType<LoadOutcome.Failed>(pin.Failure);
        Assert.Equal(LoadOutcome.SandboxRuleId, failure.RuleId);
        Assert.Contains("the repository cannot be pinned before the sandboxed load: " + words, failure.Reason, StringComparison.Ordinal);
    }

    // `path` (a file or a directory) with every permission taken; false when that does not make it unreadable here (a
    // privileged user reads it all the same).
    private static bool MadeUnreadable(string path, bool directory)
    {
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            if (directory)
            {
                _ = Directory.GetFileSystemEntries(path);
            }
            else
            {
                _ = File.ReadAllBytes(path);
            }

            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    // `action` while `directory` has mode 000, its modes given back after; the row skips where mode 000 leaves the directory
    // searchable (a privileged user).
    private static async Task WhileUnsearchableAsync(string directory, Func<Task> action)
    {
        Assert.SkipUnless(MadeUnreadable(directory, directory: true), "a mode-000 directory is searchable here (a privileged user)");
        try
        {
            await action();
        }
        finally
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // The SY-SANDBOX refusal of a changed tree, naming `path` as the first changed one.
    private static LoadOutcome.Failed AssertChanged(LoadBatchOutcome outcome, string path)
        => RepositoryPinRefusal.AssertChangedIn(outcome, path, "the repository");

    // ---- RepositoryPin.Check ----

    // A failed batch is exit 2 already: it comes back as it was, even over a tree that changed.
    [Fact]
    public async Task Check_AFailedBatch_IsReturnedUnchangedAsync()
    {
        SkipUnlessLinux();
        string file = _temp.WriteFile("a.txt", "pinned\n");
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);
        await File.WriteAllTextAsync(file, "changed\n", Token);
        LoadBatchOutcome failed = LoadBatchOutcome.Of(new LoadOutcome.Failed("the load failed"));

        Assert.Same(failed, pin.Check(failed, Token));
    }

    [Fact]
    public async Task Check_AnUnchangedTree_PassesTheBatchAsync()
    {
        SkipUnlessLinux();
        Files(("a.txt", "pinned\n"), ("sub/b.txt", "pinned\n"));
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);

        Assert.Null(pin.Failure);
        AssertPassed(pin.Check(_ok, Token));
    }

    // Two files change; the refusal names the first in ordinal order ('B' sorts before 'b'), whose name holds a control
    // character, neutralised.
    [Fact]
    public async Task Check_AChangedFile_IsSySandboxNamingTheFirstChangedPathNeutralisedAsync()
    {
        SkipUnlessLinux();
        const string controlName = "B\u0007.txt";
        Assert.NotEqual(controlName, ShownText.Neutralise(controlName), StringComparer.Ordinal);
        string first = _temp.WriteFile(controlName, "pinned\n");
        string second = _temp.WriteFile("b.txt", "pinned\n");
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);
        await File.WriteAllTextAsync(second, "changed\n", Token);
        await File.WriteAllTextAsync(first, "changed\n", Token);

        LoadOutcome.Failed failure = AssertChanged(pin.Check(_ok, Token), controlName);

        Assert.DoesNotContain("\u0007", failure.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(RepositoryPinRefusal.ChangedWords + "b.txt", failure.Reason, StringComparison.Ordinal);
    }

    // architecture.yaml at the root is pinned whatever its state: one that appears is a change.
    [Fact]
    public async Task Check_AManifestThatAppears_IsSySandboxAsync()
    {
        SkipUnlessLinux();
        _ = _temp.WriteFile("a.txt", "pinned\n");
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);
        _ = _temp.WriteFile("architecture.yaml", "version: 1\nrules: []\n");

        _ = AssertChanged(pin.Check(_ok, Token), "architecture.yaml");
    }

    // ---- RepositoryPinFiles.ListAsync ----

    [Fact]
    public async Task List_InGit_IsTrackedPlusUntrackedNotIgnoredAsync()
    {
        SkipUnlessLinux();
        await CommittedAsync((".gitignore", "bin/\n*.log\n"), ("src/a.cs", "// tracked\n"));
        Files(("src/u.cs", "// untracked\n"), ("bin/x.txt", "ignored\n"), ("run.log", "ignored\n"));

        Assert.Equal([".gitignore", "src/a.cs", "src/u.cs"], await ListedAsync());
    }

    // Outside git: every entry that is no directory, links included; .git, bin and obj are skipped by name at any depth,
    // and a link to a directory is listed as itself and never walked into.
    [Fact]
    public async Task List_OutsideGit_WalksWithoutGitBinObjOrLinkedDirectoriesAsync()
    {
        SkipUnlessLinux();
        string file = _temp.WriteFile("a.txt", "a\n");
        Files(("sub/b.txt", "b\n"), (".git/stray.txt", "skipped\n"), ("bin/c.txt", "skipped\n"), ("obj/d.txt", "skipped\n"), ("sub/obj/e.txt", "skipped\n"));
        _ = _outside.WriteFile("linked/f.txt", "outside\n");
        _ = File.CreateSymbolicLink(_temp.Combine("link.txt"), file);
        _ = Directory.CreateSymbolicLink(_temp.Combine("dirlink"), _outside.Combine("linked"));

        Assert.Equal(["a.txt", "dirlink", "link.txt", "sub/b.txt"], await ListedAsync());
    }

    // ---- the tracked entries that are no regular file (b9746ab66) ----

    // A tracked link to a directory is pinned (its target is in the fingerprint); retargeted between the pin and the check,
    // it is SY-SANDBOX naming the link.
    [Fact]
    public async Task ATrackedDirectoryLinkRetargeted_IsSySandboxNamingTheLinkAsync()
    {
        SkipUnlessLinux();
        RepositoryPin pin = await PinnedDirectoryLinkAsync();
        Files(("other/f.txt", "same\n"));

        File.Delete(_temp.Combine("lnk"));
        _ = Directory.CreateSymbolicLink(_temp.Combine("lnk"), "other");

        _ = AssertChanged(pin.Check(_ok, Token), "lnk");
    }

    // The same link left alone: no refusal, the batch comes back.
    [Fact]
    public async Task ATrackedDirectoryLinkLeftAlone_ReturnsTheBatchAsync()
    {
        SkipUnlessLinux();
        RepositoryPin pin = await PinnedDirectoryLinkAsync();

        Assert.Null(pin.Failure);
        AssertPassed(pin.Check(_ok, Token));
    }

    // A tracked gitlink (a submodule's commit) refuses the pin: SY-SANDBOX, and the listing answers the refusal with no path.
    [Fact]
    public async Task ATrackedGitlink_RefusesThePinAsync()
    {
        SkipUnlessLinux();
        await CommittedAsync(("a.txt", "a\n"));
        string head = await GitOutputAsync("rev-parse", "HEAD");
        await ToolAsync("git", Root, "update-index", "--add", "--cacheinfo", "160000," + head + ",sub");

        _ = await RepositoryPinRefusal.AssertNotPinnedAsync(Root, "sub is a submodule (a gitlink)", Token);
    }

    // A tracked dangling link is kept in the pin: retargeting it, or creating the file it names, is SY-SANDBOX naming it.
    [Theory]
    [InlineData("retarget")]
    [InlineData("create-target")]
    public async Task ATrackedDanglingLink_IsPinnedAsync(string change)
    {
        SkipUnlessLinux();
        Files(("a.txt", "a\n"));
        _ = File.CreateSymbolicLink(_temp.Combine("dang"), "missing.txt");
        await CommittedAsync();
        Assert.Contains("dang", await ListedAsync(), StringComparer.Ordinal);
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);

        if (change is "retarget")
        {
            File.Delete(_temp.Combine("dang"));
            _ = File.CreateSymbolicLink(_temp.Combine("dang"), "elsewhere.txt");
        }
        else
        {
            _ = _temp.WriteFile("missing.txt", "now here\n");
        }

        _ = AssertChanged(pin.Check(_ok, Token), "dang");
    }

    // A tracked file deleted before the pin is not listed, and the pin is taken; the file made again during the load is
    // a new file, not a change of a pinned one.
    [Fact]
    public async Task ATrackedFileDeletedBeforeThePin_IsNotListedAndItsReturnIsNotRefusedAsync()
    {
        SkipUnlessLinux();
        _ = _temp.WriteFile("keep.txt", "keep\n");
        string gone = _temp.WriteFile("gone.txt", "gone\n");
        await CommittedAsync();
        File.Delete(gone);

        IReadOnlyList<string> listed = await ListedAsync();
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);
        await File.WriteAllTextAsync(gone, "back\n", Token);

        Assert.Contains("keep.txt", listed, StringComparer.Ordinal);
        Assert.DoesNotContain("gone.txt", listed, StringComparer.Ordinal);
        Assert.Null(pin.Failure);
        AssertPassed(pin.Check(_ok, Token));
    }

    // An untracked nested repository is listed by git as `nested/`: the pin holds it without the slash, as a directory.
    [Fact]
    public async Task AnUntrackedNestedRepository_IsListedWithoutTheSlashAsADirectoryAsync()
    {
        SkipUnlessLinux();
        await CommittedAsync(("a.txt", "a\n"));
        Files(("nested/inner.txt", "inner\n"));
        await ToolAsync("git", _temp.Combine("nested"), "init", "-q");

        IReadOnlyList<string> listed = await ListedAsync();
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);

        Assert.Equal(["a.txt", "nested"], listed);
        Assert.Equal("\na directory", PinnedFileFingerprint.Of(_temp.Combine("nested")), StringComparer.Ordinal);
        AssertPassed(pin.Check(_ok, Token));
    }

    // git answers the root probe but its listing fails (an index that is no index): the pin cannot be taken, SY-SANDBOX.
    [Fact]
    public async Task AGitListingThatFails_IsSySandboxCannotBePinnedAsync()
    {
        SkipUnlessLinux();
        await CommittedAsync(("a.txt", "a\n"));
        await File.WriteAllBytesAsync(_temp.Combine(".git", "index"), "this is no index file"u8.ToArray(), Token);

        _ = await RepositoryPinRefusal.AssertNotPinnedAsync(Root, "git ls-files", Token);
    }

    // ---- untracked build output in bin/ and obj/ (bbc0683fe) ----

    // A repository with no ignore rule for obj/: the restore rewrites its untracked outputs on every run, and the pin leaves
    // them alone.
    [Fact]
    public async Task AnUntrackedObjFileRewritten_IsNotRefusedAsync()
    {
        SkipUnlessLinux();
        await CommittedAsync(("src/App/Foo.cs", "// tracked\n"));
        string output = _temp.WriteFile("obj/x.json", "{ \"run\": 1 }\n");
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);

        await File.WriteAllTextAsync(output, "{ \"run\": 2 }\n", Token);

        Assert.Null(pin.Failure);
        AssertPassed(pin.Check(_ok, Token));
    }

    // Untracked entries with a whole bin or obj segment are left out; an untracked source beside them is listed.
    [Fact]
    public async Task List_LeavesOutUntrackedBinAndObjEntriesAsync()
    {
        SkipUnlessLinux();
        await CommittedAsync(("src/App/App.csproj", "<Project />\n"));
        Files(("src/App/obj/a.json", "{}\n"), ("bin/b.dll", "not a dll\n"), ("src/App/Foo.cs", "// untracked\n"));

        Assert.Equal(["src/App/App.csproj", "src/App/Foo.cs"], await ListedAsync());
    }

    // A tracked file under obj/ (added with -f) is committed state: still pinned, and its rewrite is SY-SANDBOX naming it.
    [Fact]
    public async Task ATrackedFileUnderObjRewritten_IsSySandboxNamingItAsync()
    {
        SkipUnlessLinux();
        Files((".gitignore", "obj/\n"));
        string tracked = _temp.WriteFile("src/App/obj/kept.json", "{ \"run\": 1 }\n");
        await CommittedAsync();
        await ToolAsync("git", Root, "add", "-f", "src/App/obj/kept.json");
        await ToolAsync("git", Root, "-c", "user.name=fixture", "-c", "user.email=fixture@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "forced");
        Assert.Contains("src/App/obj/kept.json", await ListedAsync(), StringComparer.Ordinal);
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);

        await File.WriteAllTextAsync(tracked, "{ \"run\": 2 }\n", Token);

        _ = AssertChanged(pin.Check(_ok, Token), "src/App/obj/kept.json");
    }

    // Only a WHOLE bin or obj segment is build output: src/objects/Foo.cs and robin.txt stay pinned.
    [Theory]
    [InlineData("src/objects/Foo.cs")]
    [InlineData("robin.txt")]
    public async Task AnUntrackedPathThatOnlyContainsBinOrObj_IsStillPinnedAsync(string path)
    {
        SkipUnlessLinux();
        await CommittedAsync(("a.txt", "a\n"));
        string file = _temp.WriteFile(path, "pinned\n");
        Assert.Contains(path, await ListedAsync(), StringComparer.Ordinal);
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);

        await File.WriteAllTextAsync(file, "changed\n", Token);

        _ = AssertChanged(pin.Check(_ok, Token), path);
    }

    // ---- the root manifest the pin read, carried to the check (7451c79c7, 4557f3195) ----

    // An Ok outcome of an empty solution that has passed no pin.
    private static LoadOutcome.Ok UnpinnedOk(AdhocWorkspace workspace) => new(new LoadedSolution(workspace.CurrentSolution, []), []);

    // The root manifest an Ok outcome carries after the pin of the root passed its check.
    private async Task<PinnedManifest> CarriedManifestAsync()
    {
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);
        Assert.Null(pin.Failure);
        using AdhocWorkspace workspace = new();
        LoadOutcome.Ok ok = UnpinnedOk(workspace);
        Assert.Null(ok.PinnedManifest);

        LoadBatchOutcome checkedBatch = pin.Check(new LoadBatchOutcome(Failure: null, Loaded: [ok]), Token);

        Assert.Null(checkedBatch.Failure);
        return Assert.IsType<PinnedManifest>(Assert.Single(checkedBatch.Loaded).PinnedManifest);
    }

    // Review minor 2 (fail closed): an Ok that passed no pin has no manifest to judge; asking for it throws, naming #1419,
    // where on bf08b72d0 a missing pin fell back to a fresh read of the disk after the sandboxed load.
    [Fact]
    public void AnOkThatPassedNoPin_RequirePinnedManifestThrows()
    {
        using AdhocWorkspace workspace = new();
        LoadOutcome.Ok ok = UnpinnedOk(workspace);

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => ok.RequirePinnedManifest());

        Assert.Contains("#1419", thrown.Message, StringComparison.Ordinal);
    }

    // Row 3: an Ok outcome that passes the check carries the root manifest's text as the pin read it, with the fingerprint
    // of those bytes.
    [Fact]
    public async Task Check_AnOkOutcomeCarriesTheManifestTextReadAtPinTimeAsync()
    {
        SkipUnlessLinux();
        const string Manifest = "version: 1\nrules: []\n";
        Files(("architecture.yaml", Manifest), ("a.txt", "a\n"));

        PinnedManifest carried = await CarriedManifestAsync();

        Assert.Equal(Manifest, carried.Text);
        Assert.Null(carried.Problem);
        Assert.Equal(PinnedFileFingerprint.Of(_temp.Combine("architecture.yaml")), carried.Fingerprint, StringComparer.Ordinal);
    }

    // Row 5: a missing root manifest does not refuse the pin; its SY-MANIFEST problem (ManifestReader's words) is carried
    // to the later read, which throws it even once a manifest is on disk: the manifest is not read again.
    [Fact]
    public async Task AMissingRootManifest_IsCarriedAsItsProblemAndNotReadAgainAsync()
    {
        SkipUnlessLinux();
        Files(("a.txt", "a\n"));
        string missing = Assert.Throws<ManifestMissingException>(() => ManifestReader.Read(Root)).Message;

        PinnedManifest carried = await CarriedManifestAsync();
        _ = _temp.WriteFile("architecture.yaml", CheckFixtures.AppUsesCore);

        Assert.Null(carried.Text);
        Assert.Equal(missing, carried.Problem);
        Assert.True(PinnedFileFingerprint.IsGone(carried.Fingerprint), carried.Fingerprint);
        Assert.Equal(missing, Assert.Throws<ManifestMissingException>(() => ManifestReader.Read(Root, carried)).Message);
        Assert.Equal("p", Assert.Single(ManifestReader.Read(Root).Manifest.Rules).Principle);
    }

    // Round 3, stricter: a root architecture.yaml that is a symbolic link to a valid manifest, a second hard name of one, or
    // a FIFO is pinned (its fingerprint holds the entry) but read as an SY-MANIFEST problem: the problem is carried, and the
    // later read throws it where a fresh read of the link or the second name would parse the policy. On 7451c79c7 the pin
    // read the text through the link (and the outcome had no PinnedManifest).
    [Theory]
    [InlineData("symbolic link")]
    [InlineData("hard link")]
    [InlineData("FIFO")]
    public async Task ARootManifestThatIsNotOneRegularFile_IsCarriedAsSyManifestAsync(string kind)
    {
        SkipUnlessLinux();
        string manifest = _temp.Combine("architecture.yaml");
        Files(("policy/strict.yaml", CheckFixtures.AppDoesNotUseCore));
        string reason = kind switch
        {
            "symbolic link" => manifest + " is a symbolic link, and the read does not follow it",
            "hard link" => "it has more than one hard link",
            _ => "it is a FIFO, not a regular file",
        };
        if (kind is "symbolic link")
        {
            _ = File.CreateSymbolicLink(manifest, "policy/strict.yaml");
        }
        else if (kind is "hard link")
        {
            await ToolAsync("ln", Root, "policy/strict.yaml", "architecture.yaml");
        }
        else
        {
            await ToolAsync("mkfifo", Root, "architecture.yaml");
        }

        PinnedManifest carried = await CarriedManifestAsync();

        ManifestReadRefusal.AssertRefused<ManifestMissingException>(carried.Text, carried.Problem, () => ManifestReader.Read(Root, carried), manifest, reason);
        if (kind is "FIFO")
        {
            return;
        }

        Assert.Equal("p", Assert.Single(ManifestReader.Read(Root).Manifest.Rules).Principle);
    }

    // Row 4: a listed file with mode 000, and an unreadable root manifest, refuse the pin: it would pin nothing.
    [Theory]
    [InlineData("sub/locked.txt")]
    [InlineData("architecture.yaml")]
    public async Task AnUnreadableEntry_RefusesThePinAsync(string path)
    {
        SkipUnlessLinux();
        string file = _temp.WriteFile(path, "locked\n");
        Files(("a.txt", "a\n"));
        Assert.SkipUnless(MadeUnreadable(file, directory: false), "a mode-000 file is readable here (a privileged user)");
        try
        {
            await AssertPinRefusedAsync(path + " cannot be read or stat'ed");
        }
        finally
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    // Row 4: a tracked file under a directory the pin cannot search refuses the pin too.
    [Fact]
    public async Task ATrackedFileUnderAnUnsearchableDirectory_RefusesThePinAsync()
    {
        SkipUnlessLinux();
        await CommittedAsync(("a.txt", "a\n"), ("sub/f.txt", "f\n"));

        await WhileUnsearchableAsync(_temp.Combine("sub"), async () => await AssertPinRefusedAsync(string.Empty));
    }

    // ---- links whose target the followed stat cannot reach, and names that are no UTF-8 (review minors 4 and 5) ----

    // Minor 4: a tracked link that loops on itself (ELOOP) pins as unfollowable, so an ordinary repository with one is not
    // refused; retargeting it after the pin is a change. On bf08b72d0 the ELOOP read as unreadable and refused the pin.
    [Fact]
    public async Task ATrackedSelfLoopLink_PinsAndARetargetIsSySandboxAsync()
    {
        SkipUnlessLinux();
        string loop = _temp.Combine("loop");
        _ = File.CreateSymbolicLink(loop, "loop");
        await CommittedAsync(("a.txt", "a\n"));
        RepositoryPin pin = await RepositoryPin.TakeAsync(Root, Token);
        Assert.Null(pin.Failure);

        File.Delete(loop);
        _ = File.CreateSymbolicLink(loop, "a.txt");

        _ = AssertChanged(pin.Check(_ok, Token), "loop");
    }

    // Minor 4: a tracked link into an ignored directory with mode 000 (EACCES on the followed stat) pins; the directory made
    // searchable again before the check changes what the link leads to, a change. On bf08b72d0 the pin was refused.
    [Fact]
    public async Task ATrackedLinkIntoAnUnsearchableDirectory_PinsAndItsTargetBecomingReachableIsSySandboxAsync()
    {
        SkipUnlessLinux();
        _ = File.CreateSymbolicLink(_temp.Combine("in"), "locked/t.txt");
        await CommittedAsync((".gitignore", "locked/\n"), ("locked/t.txt", "t\n"));
        RepositoryPin? pin = null;

        await WhileUnsearchableAsync(_temp.Combine("locked"), async () => pin = await RepositoryPin.TakeAsync(Root, Token));

        Assert.NotNull(pin);
        Assert.Null(pin.Failure);
        _ = AssertChanged(pin.Check(_ok, Token), "in");
    }

    // Minor 5: a tracked file whose name holds the byte 0xff (no UTF-8) is listed by git as U+FFFD, a name no file has: the
    // pin refuses instead of dropping the entry as gone. On bf08b72d0 the entry was dropped and the pin taken. The name is
    // made by the shell, whose argument bytes the BCL cannot spell; a file system that refuses it skips the row.
    [Fact]
    public async Task ATrackedFileWhoseNameIsNoUtf8_RefusesThePinAsync()
    {
        SkipUnlessLinux();
        await ToolAsync("sh", Root, "-c", "printf 'x\\n' > \"$(printf 'bad\\377.txt')\"");
        Assert.SkipUnless(Directory.EnumerateFiles(Root).Any(static name => name.Contains('\uFFFD', StringComparison.Ordinal)), "the file system here keeps no name that is not UTF-8");
        await CommittedAsync(("a.txt", "a\n"));

        _ = await RepositoryPinRefusal.AssertNotPinnedAsync(Root, "its name is not valid UTF-8", Token);
    }
}
