using System.Runtime.Versioning;
using Sy11a.Gate.Affected;
using Sy11a.Lint.Tests;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// The vacuity base tree (#1120, R-103) on a real git repository: a detached worktree at the base commit, the head's
/// non-production paths laid over it, the base version put back, and every trace removed again. The security rows are
/// the ones that matter: no link is read or written through, the tree never lives in the checkout, the checkout does
/// not run a filter driver of the repository, and a failed creation leaves no worktree behind.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BaseTreeTests : IDisposable
{
    private readonly TempDirectory _root = new();

    private string Repository => _root.Combine("repo");

    private string Temp => _root.Combine("temp");

    public void Dispose() => _root.Dispose();

    private async Task<string> InitAsync()
    {
        await Git.InitAsync(Repository);
        _ = Directory.CreateDirectory(Temp);
        WriteRepo("src/Lib/A.cs", "base-prod");
        WriteRepo("tests/T/T.cs", "base-test");
        _ = await Git.RunAsync(Repository, "add", "-A");
        _ = await Git.RunAsync(Repository, "commit", "-q", "-m", "base");
        return await Git.RunAsync(Repository, "rev-parse", "HEAD");
    }

    private void WriteRepo(string path, string content)
    {
        string full = Path.Combine(Repository, path);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private async Task<int> WorktreeCountAsync()
    {
        string list = await Git.RunAsync(Repository, "worktree", "list", "--porcelain");
        return list.Split('\n').Count(static line => line.StartsWith("worktree ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheTreeIsTheBaseCommit_TheOverlayLaysTheHeadOver_AndDisposalRemovesEverythingAsync()
    {
        string baseSha = await InitAsync();
        WriteRepo("src/Lib/A.cs", "head-prod");
        WriteRepo("tests/T/T.cs", "head-test");
        WriteRepo("tests/T/New.cs", "head-new");

        BaseTree tree = await BaseTree.CreateAsync(Repository, Temp, baseSha, problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken);
        string root = tree.Root;
        Assert.True(PathHelperUnder(root, Temp));
        Assert.Equal("base-prod", await File.ReadAllTextAsync(Path.Combine(root, "src/Lib/A.cs"), TestContext.Current.CancellationToken));
        Assert.Equal(2, await WorktreeCountAsync());

        Assert.Null(tree.Overlay(["tests/T/T.cs", "tests/T/New.cs"]));

        Assert.Equal("head-test", await File.ReadAllTextAsync(Path.Combine(root, "tests/T/T.cs"), TestContext.Current.CancellationToken));
        Assert.Equal("head-new", await File.ReadAllTextAsync(Path.Combine(root, "tests/T/New.cs"), TestContext.Current.CancellationToken));
        Assert.Equal("base-prod", await File.ReadAllTextAsync(Path.Combine(root, "src/Lib/A.cs"), TestContext.Current.CancellationToken));

        Assert.Null(tree.RestoreBase(["tests/T/T.cs", "tests/T/New.cs"]));

        Assert.Equal("base-test", await File.ReadAllTextAsync(Path.Combine(root, "tests/T/T.cs"), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(root, "tests/T/New.cs")));

        await tree.DisposeAsync();

        Assert.Null(tree.CleanupProblem);
        Assert.False(Directory.Exists(root));
        Assert.Empty(Directory.GetFileSystemEntries(Temp));
        Assert.Equal(1, await WorktreeCountAsync());
    }

    [Fact]
    public async Task AFileTheHeadDeletedIsDeletedInTheTree_AndRestoredByRestoreBaseAsync()
    {
        string baseSha = await InitAsync();
        File.Delete(Path.Combine(Repository, "tests/T/T.cs"));

        await using BaseTree tree = await BaseTree.CreateAsync(Repository, Temp, baseSha, problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken);
        Assert.Null(tree.Overlay(["tests/T/T.cs"]));
        Assert.False(File.Exists(Path.Combine(tree.Root, "tests/T/T.cs")));

        Assert.Null(tree.RestoreBase(["tests/T/T.cs"]));

        Assert.Equal("base-test", await File.ReadAllTextAsync(Path.Combine(tree.Root, "tests/T/T.cs"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ALinkInTheHeadCheckout_RefusesTheOverlayAndWritesNothingAsync()
    {
        string baseSha = await InitAsync();
        string outside = _root.WriteFile("outside.txt", "secret");
        File.Delete(Path.Combine(Repository, "tests/T/T.cs"));
        _ = File.CreateSymbolicLink(Path.Combine(Repository, "tests/T/T.cs"), outside);

        await using BaseTree tree = await BaseTree.CreateAsync(Repository, Temp, baseSha, problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken);
        string? refusal = tree.Overlay(["tests/T/T.cs"]);

        Assert.NotNull(refusal);
        Assert.Contains("link", refusal, StringComparison.Ordinal);
        Assert.Equal("base-test", await File.ReadAllTextAsync(Path.Combine(tree.Root, "tests/T/T.cs"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ALinkPlantedAfterTheOverlay_IsNotWrittenThroughByRestoreBaseAsync()
    {
        string baseSha = await InitAsync();
        string outside = _root.WriteFile("outside.txt", "secret");
        WriteRepo("tests/T/T.cs", "head-test");

        await using BaseTree tree = await BaseTree.CreateAsync(Repository, Temp, baseSha, problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken);
        Assert.Null(tree.Overlay(["tests/T/T.cs"]));

        // PR code ran in the tree and swapped the overlaid file for a link.
        string target = Path.Combine(tree.Root, "tests/T/T.cs");
        File.Delete(target);
        _ = File.CreateSymbolicLink(target, outside);

        string? refusal = tree.RestoreBase(["tests/T/T.cs"]);

        Assert.NotNull(refusal);
        Assert.Contains("link", refusal, StringComparison.Ordinal);
        Assert.Equal("secret", await File.ReadAllTextAsync(outside, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ALinkPlantedOnTheWayAfterTheOverlay_IsNotWrittenThroughByRestoreBaseAsync()
    {
        string baseSha = await InitAsync();
        string elsewhere = _root.Combine("elsewhere");
        _ = Directory.CreateDirectory(elsewhere);
        WriteRepo("tests/T/T.cs", "head-test");

        await using BaseTree tree = await BaseTree.CreateAsync(Repository, Temp, baseSha, problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken);
        Assert.Null(tree.Overlay(["tests/T/T.cs"]));

        string directory = Path.Combine(tree.Root, "tests/T");
        Directory.Delete(directory, recursive: true);
        _ = File.CreateSymbolicLink(directory, elsewhere);

        string? refusal = tree.RestoreBase(["tests/T/T.cs"]);

        Assert.NotNull(refusal);
        Assert.Empty(Directory.GetFiles(elsewhere));
    }

    [Fact]
    public async Task ALinkInTheBaseTree_RefusesTheOverlayAndWritesNothingThroughItAsync()
    {
        await Git.InitAsync(Repository);
        _ = Directory.CreateDirectory(Temp);
        string target = _root.Combine("elsewhere");
        _ = Directory.CreateDirectory(target);
        WriteRepo("tests/T/T.cs", "base-test");
        _ = File.CreateSymbolicLink(Path.Combine(Repository, "tests/Dir"), target);
        _ = await Git.RunAsync(Repository, "add", "-A");
        _ = await Git.RunAsync(Repository, "commit", "-q", "-m", "base with a link");
        string baseSha = await Git.RunAsync(Repository, "rev-parse", "HEAD");

        // At the head the link is a real directory holding a file, so the head side of the way is clear.
        File.Delete(Path.Combine(Repository, "tests/Dir"));
        WriteRepo("tests/Dir/x.cs", "head-file");

        await using BaseTree tree = await BaseTree.CreateAsync(Repository, Temp, baseSha, problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken);
        string? refusal = tree.Overlay(["tests/Dir/x.cs"]);

        Assert.NotNull(refusal);
        Assert.Contains("base tree", refusal, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(target));
    }

    // The cleanup removes the tree by descriptor: a link planted inside it (by a run's own code, or swapped in) is unlinked
    // as it stands and never entered, so the directory it names keeps its content.
    [Fact]
    public async Task ALinkPlantedInTheTree_IsUnlinkedByTheCleanupAndItsTargetSurvivesAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the descriptor-relative delete is Linux behaviour");
        string baseSha = await InitAsync();
        string outside = _root.Combine("elsewhere");
        _ = Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "precious.txt"), "keep", TestContext.Current.CancellationToken);
        BaseTree tree = await BaseTree.CreateAsync(Repository, Temp, baseSha, problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken);
        string root = tree.Root;
        _ = Directory.CreateSymbolicLink(Path.Combine(root, "src", "planted"), outside);

        await tree.DisposeAsync();

        Assert.Null(tree.CleanupProblem);
        Assert.False(Directory.Exists(root));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(outside, "precious.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ATempRootInsideTheRepository_IsRefusedAndNoWorktreeIsMadeAsync()
    {
        string baseSha = await InitAsync();
        string inside = Path.Combine(Repository, "scratch");
        _ = Directory.CreateDirectory(inside);

        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await BaseTree.CreateAsync(Repository, inside, baseSha, problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken));

        Assert.Equal(1, await WorktreeCountAsync());
        Assert.Empty(Directory.GetFileSystemEntries(inside));
    }

    [Theory]
    [InlineData("master")]
    [InlineData("--detach")]
    [InlineData("0123456")]
    public async Task ABaseThatIsNotAFullObjectName_IsRefusedAsync(string baseRef)
    {
        _ = await InitAsync();

        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await BaseTree.CreateAsync(Repository, Temp, baseRef, problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken));

        Assert.Equal(1, await WorktreeCountAsync());
    }

    [Fact]
    public async Task AFailedCreation_LeavesNoWorktreeAndNoDirectoryAsync()
    {
        _ = await InitAsync();

        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await BaseTree.CreateAsync(Repository, Temp, new string('0', 40), problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken));

        Assert.Equal(1, await WorktreeCountAsync());
        Assert.Empty(Directory.GetFileSystemEntries(Temp));
    }

    [Fact]
    public async Task TheCheckoutDoesNotRunAFilterDriverOfTheRepositoryAsync()
    {
        string baseSha = await InitAsync();
        string marker = _root.Combine("smudge-ran");
        WriteRepo(".gitattributes", "*.cs filter=evil\n");
        _ = await Git.RunAsync(Repository, "add", "-A");
        _ = await Git.RunAsync(Repository, "commit", "-q", "-m", "attributes");
        baseSha = await Git.RunAsync(Repository, "rev-parse", "HEAD");
        _ = await Git.RunAsync(Repository, "config", "filter.evil.smudge", $"touch {marker}; cat");
        _ = await Git.RunAsync(Repository, "config", "filter.evil.process", $"touch {marker}");

        await using BaseTree tree = await BaseTree.CreateAsync(Repository, Temp, baseSha, problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken);

        Assert.True(File.Exists(Path.Combine(tree.Root, "tests/T/T.cs")));
        Assert.False(File.Exists(marker), "the repository's smudge filter ran during the base checkout");
    }

    [Fact]
    public async Task APostCheckoutHookOfTheRepository_DoesNotRunAsync()
    {
        string baseSha = await InitAsync();
        string marker = _root.Combine("hook-ran");
        string hook = Path.Combine(Repository, ".git", "hooks", "post-checkout");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        await File.WriteAllTextAsync(hook, $"#!/bin/sh\ntouch '{marker}'\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        await using BaseTree tree = await BaseTree.CreateAsync(Repository, Temp, baseSha, problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken);

        Assert.True(Directory.Exists(tree.Root));
        Assert.False(File.Exists(marker), "the repository's post-checkout hook ran during the base checkout");
    }

    // The descriptor delete of the cleanup meets an entry it cannot remove (a read-only directory planted in the work
    // directory): the worktree's registration still goes, and the refusal is reported once, naming the work directory and
    // the entry, never swallowed.
    [Fact]
    public async Task ACleanupThatCannotRemoveAnEntry_ReportsTheRefusalAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the descriptor-relative delete is Linux behaviour");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process removes a name from a read-only directory");
        string baseSha = await InitAsync();
        List<string> reported = [];
        BaseTree tree = await BaseTree.CreateAsync(Repository, Temp, baseSha, problem => reported.Add(problem), TestContext.Current.CancellationToken);
        string workRoot = Path.GetDirectoryName(tree.Root)!;
        string locked = Path.Combine(workRoot, "locked");
        _ = Directory.CreateDirectory(locked);
        string kept = Path.Combine(locked, "kept.txt");
        await File.WriteAllTextAsync(kept, "kept", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            await tree.DisposeAsync();

            string problem = Assert.Single(reported);
            Assert.Equal(problem, tree.CleanupProblem);
            Assert.StartsWith($"could not delete {workRoot}: could not remove {kept}: ", problem, StringComparison.Ordinal);
            Assert.True(File.Exists(kept));
            Assert.False(Directory.Exists(tree.Root));
            Assert.Equal(1, await WorktreeCountAsync());
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // A creation that fails before its work directory exists (the temp root cannot be written in): the cleanup finds no
    // tree to remove and reports nothing, and the creation's own failure is what the caller sees.
    [Fact]
    public async Task ACreationThatCannotMakeItsWorkDirectory_ThrowsAndTheCleanupReportsNothingAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the descriptor-relative delete is Linux behaviour");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged process writes in a read-only directory");
        string baseSha = await InitAsync();
        File.SetUnixFileMode(Temp, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            _ = await Assert.ThrowsAsync<UnauthorizedAccessException>(
                async () => await BaseTree.CreateAsync(Repository, Temp, baseSha, problem => NoCleanupProblem(problem), TestContext.Current.CancellationToken));

            Assert.Empty(Directory.GetFileSystemEntries(Temp));
            Assert.Equal(1, await WorktreeCountAsync());
        }
        finally
        {
            File.SetUnixFileMode(Temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void NoCleanupProblem(string problem) => Assert.Fail("the cleanup reported a problem: " + problem);

    private static bool PathHelperUnder(string path, string directory) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(directory) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
}
