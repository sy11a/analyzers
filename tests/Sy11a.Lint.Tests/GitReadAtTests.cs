using System.Diagnostics;
using Sy11a.Gate.Affected;

namespace Sy11a.Lint.Tests;

[Collection(GitReadAtTests.SerialName)]
public sealed class GitReadAtTests : IAsyncLifetime
{
    public const string SerialName = "GitReadAtSerial";

    [CollectionDefinition(SerialName, DisableParallelization = true)]
    public sealed class ReadAtSerial;

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-readat-").FullName;
    private string _sha = string.Empty;

    public async ValueTask InitializeAsync()
    {
        await Git.InitAsync(_root);
        Write("present.txt", "hello\n");
        _ = await Git.RunAsync(_root, "add", "-A");
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", "initial");
        _sha = await Git.RunAsync(_root, "rev-parse", "HEAD");
    }

    public ValueTask DisposeAsync()
    {
        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ReadAt_ReturnsTheTextOfAnExistingPathAsync()
    {
        string? text = await GitChanges.ReadAtAsync(_root, _sha, "present.txt", TestContext.Current.CancellationToken);

        Assert.Equal("hello\n", text);
    }

    [Fact]
    public async Task ReadAt_ReturnsNullForAMissingPath_UnderAGermanLocaleAsync()
    {
        // The test is only worth something when git itself speaks German here:
        // ask git directly, bypassing GitChanges, and skip when it does not.
        (int exitCode, string errors) = await ProbeAsync(_root, ["cat-file", "blob", "HEAD:missing"], ("LC_ALL", "de_DE.UTF-8"), ("LANGUAGE", "de"));
        Assert.NotEqual(0, exitCode);
        if (errors.Contains("does not exist", StringComparison.Ordinal) || errors.Contains("exists on disk", StringComparison.Ordinal))
        {
            Assert.Skip($"git does not speak German here (de_DE locale or git translation missing): {errors.Trim()}");
        }

        using EnvironmentScope scope = new(("LC_ALL", "de_DE.UTF-8"), ("LANGUAGE", "de"));

        string? text = await GitChanges.ReadAtAsync(_root, _sha, "missing.txt", TestContext.Current.CancellationToken);

        Assert.Null(text);
    }

    [Fact]
    public async Task ReadAt_ReturnsNullForAMissingPath_UnderTheCLocaleAsync()
    {
        using EnvironmentScope scope = new(("LC_ALL", "C"), ("LANGUAGE", null));

        string? text = await GitChanges.ReadAtAsync(_root, _sha, "missing.txt", TestContext.Current.CancellationToken);

        Assert.Null(text);
    }

    [Fact]
    public async Task ReadAt_ReturnsNullForAnUntrackedPathOnDiskAsync()
    {
        Write("untracked.txt", "u\n");

        string? text = await GitChanges.ReadAtAsync(_root, _sha, "untracked.txt", TestContext.Current.CancellationToken);

        Assert.Null(text);
    }

    [Fact]
    public async Task ReadAt_Throws_WhenThePathExistsButItsBlobIsCorruptAsync()
    {
        // ls-tree reads trees only, so it still finds the entry of a blob
        // that is there but cannot be inflated. The read fails while the
        // entry exists: a real failure, not a missing path.
        string blob = await Git.RunAsync(_root, "rev-parse", $"{_sha}:present.txt");
        string objectFile = Path.Combine(_root, ".git", "objects", blob[..2], blob[2..]);
        File.SetAttributes(objectFile, FileAttributes.Normal);
        await File.WriteAllTextAsync(objectFile, "not a zlib stream", TestContext.Current.CancellationToken);

        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.ReadAtAsync(_root, _sha, "present.txt", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAt_Throws_ForAWellFormedShaThatDoesNotExistAsync()
    {
        string absent = new('a', 40);

        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.ReadAtAsync(_root, absent, "present.txt", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAt_Throws_ForAnUnknownRefNameAsync()
    {
        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.ReadAtAsync(_root, "no-such-branch", "present.txt", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAt_ReturnsNullForAMissingNameWithGlobCharacters_WhenAMatchingSiblingExistsAsync()
    {
        Write("a1.txt", "one\n");
        string sha = await CommitAllAsync("sibling");

        Assert.Null(await GitChanges.ReadAtAsync(_root, sha, "a?.txt", TestContext.Current.CancellationToken));
        Assert.Null(await GitChanges.ReadAtAsync(_root, sha, "a*.txt", TestContext.Current.CancellationToken));
        Assert.Null(await GitChanges.ReadAtAsync(_root, sha, "a[1].txt", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAt_ReadsAFileLiterallyNamedWithAGlobCharacterAsync()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("'?' is not a legal file name character on Windows.");
        }

        Write("a?.txt", "glob\n");

        string sha = await CommitAllAsync("glob name");

        Assert.Equal("glob\n", await GitChanges.ReadAtAsync(_root, sha, "a?.txt", TestContext.Current.CancellationToken));
    }

    // A path that names a tree entry is no file: the read answers null, while
    // the file under the directory still reads. The glob cases check that the
    // directory name is matched literally, not as a pattern; the nested cases
    // that ls-tree answers the tree entry of the asked path itself.
    [Theory]
    [InlineData("src/a.txt", "src")]
    [InlineData("d?r/a.txt", "d?r")]
    [InlineData("d?r/a.txt", "d*")]
    [InlineData("src/sub/a.txt", "src/sub")]
    [InlineData("src/sub/a.txt", "src")]
    public async Task ReadAt_ReturnsNullForADirectoryPathAsync(string fileUnderTheDirectory, string directoryPath)
    {
        Write(fileUnderTheDirectory, "a\n");
        string sha = await CommitAllAsync("dir");

        Assert.Null(await GitChanges.ReadAtAsync(_root, sha, directoryPath, TestContext.Current.CancellationToken));
        Assert.Equal("a\n", await GitChanges.ReadAtAsync(_root, sha, fileUnderTheDirectory, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAt_ReturnsNullForASubmodulePathAsync()
    {
        _ = await Git.RunAsync(_root, "update-index", "--add", "--cacheinfo", $"160000,{_sha},vendor/sub");
        string sha = await CommitAsync("gitlink");

        // The precondition: the entry really is a gitlink.
        Assert.StartsWith("160000 commit ", await Git.RunAsync(_root, "ls-tree", sha, "vendor/sub"), StringComparison.Ordinal);

        Assert.Null(await GitChanges.ReadAtAsync(_root, sha, "vendor/sub", TestContext.Current.CancellationToken));
        Assert.Null(await GitChanges.ReadAtAsync(_root, sha, "vendor", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAt_KeepsTheBytesOfAFileAsItIs_CrLfIncludedAsync()
    {
        const string content = "one\r\ntwo\r\n\r\nthree";
        await File.WriteAllBytesAsync(Path.Combine(_root, "crlf.txt"), System.Text.Encoding.UTF8.GetBytes(content), TestContext.Current.CancellationToken);
        _ = await Git.RunAsync(_root, "config", "core.autocrlf", "false");
        string sha = await CommitAllAsync("crlf");

        Assert.Equal(content, await GitChanges.ReadAtAsync(_root, sha, "crlf.txt", TestContext.Current.CancellationToken));
    }

    // `src/` makes ls-tree list the children, not the entry `src`. The first
    // child is a blob (`src/a.txt`) or a tree entry (`src/sub`); either way the
    // entry's path is not the asked path, so the answer fails closed: it must
    // not read as "no file".
    [Theory]
    [InlineData("src/a.txt")]
    [InlineData("src/sub/a.txt")]
    public async Task ReadAt_Throws_ForADirectoryPathWithATrailingSlashAsync(string firstFileUnderSrc)
    {
        Write(firstFileUnderSrc, "a\n");
        string sha = await CommitAllAsync("dir");

        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.ReadAtAsync(_root, sha, "src/", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAt_ReadsAPathThatStartsWithADashAsync()
    {
        Write("-notes.md", "dash\n");
        string sha = await CommitAllAsync("dash");

        Assert.Equal("dash\n", await GitChanges.ReadAtAsync(_root, sha, "-notes.md", TestContext.Current.CancellationToken));
        Assert.Null(await GitChanges.ReadAtAsync(_root, sha, "-absent.md", TestContext.Current.CancellationToken));
    }

    // The origin is gone in both cases. With GIT_NO_LAZY_FETCH git does not even try to fetch the blob; without it git tries and
    // the fetch fails. Either way the blob is absent and the read must throw, never answer null.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadAt_Throws_OnABlobNonePartialCloneWhoseOriginIsGoneForAnExistingPathAsync(bool noLazyFetch)
    {
        using TempDirectory temp = new();
        string clone = await PartialCloneAsync(temp.Path, "blob:none", ("a.txt", "hello\n"));
        string sha = await Git.RunAsync(clone, "rev-parse", "HEAD");
        (string Name, string? Value)[] environment =
        [
            ("GIT_TERMINAL_PROMPT", "0"),
            ("GIT_NO_LAZY_FETCH", noLazyFetch ? "1" : null),
        ];
        using EnvironmentScope scope = new(environment);

        // The blob is really absent: the precondition of the test.
        string blob = await Git.RunAsync(clone, "rev-parse", $"{sha}:a.txt");
        (int catExit, _) = await ProbeAsync(clone, ["cat-file", "-e", blob], environment);
        Assert.NotEqual(0, catExit);

        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.ReadAtAsync(clone, sha, "a.txt", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAt_Throws_OnAnOfflineTreeZeroPartialCloneForAnExistingNestedPathAsync()
    {
        using TempDirectory temp = new();
        string clone = await PartialCloneAsync(temp.Path, "tree:0", ("dir/sub/a.txt", "hello\n"));
        string sha = await Git.RunAsync(clone, "rev-parse", "HEAD");
        using EnvironmentScope scope = new(("GIT_NO_LAZY_FETCH", "1"));

        _ = await Assert.ThrowsAsync<AffectedException>(
            async () => await GitChanges.ReadAtAsync(clone, sha, "dir/sub/a.txt", TestContext.Current.CancellationToken));
    }

    private static async Task<string> PartialCloneAsync(string parent, string filter, params (string Path, string Content)[] files)
    {
        string source = System.IO.Path.Combine(parent, "source");
        string clone = System.IO.Path.Combine(parent, "clone");
        await Git.InitAsync(source);
        _ = await Git.RunAsync(source, "config", "uploadpack.allowFilter", "true");
        foreach ((string path, string content) in files)
        {
            string full = System.IO.Path.Combine(source, path);
            _ = Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, content, TestContext.Current.CancellationToken);
        }

        _ = await Git.RunAsync(source, "add", "-A");
        _ = await Git.RunAsync(source, "commit", "-q", "-m", "initial");
        _ = await Git.RunAsync(parent, "clone", "-q", $"--filter={filter}", "--no-checkout", "file://" + source, clone);
        _ = await Git.RunAsync(clone, "config", "user.name", "Test");

        // Offline: the remote is gone, so nothing can be fetched afterwards.
        _ = await Git.RunAsync(clone, "remote", "set-url", "origin", "file://" + System.IO.Path.Combine(parent, "gone"));
        Directory.Delete(source, recursive: true);
        return clone;
    }

    // Runs git without GitChanges and without asserting the exit code.
    private static async Task<(int ExitCode, string Errors)> ProbeAsync(
        string directory,
        string[] arguments,
        params (string Name, string? Value)[] environment)
    {
        ProcessStartInfo startInfo = new("git")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = System.IO.Path.Combine(directory, ".no-global-gitconfig");
        foreach ((string name, string? value) in environment)
        {
            if (value is null)
            {
                _ = startInfo.Environment.Remove(name);
            }
            else
            {
                startInfo.Environment[name] = value;
            }
        }

        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        _ = await stdout;
        return (process.ExitCode, await stderr);
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("sy11a-readat-clone-").FullName;

        public void Dispose()
        {
            foreach (string file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(Path, recursive: true);
        }
    }

    private async Task<string> CommitAllAsync(string message)
    {
        _ = await Git.RunAsync(_root, "add", "-A");
        return await CommitAsync(message);
    }

    private async Task<string> CommitAsync(string message)
    {
        _ = await Git.RunAsync(_root, "commit", "-q", "-m", message);
        return await Git.RunAsync(_root, "rev-parse", "HEAD");
    }

    private void Write(string relativePath, string content)
    {
        string full = Path.Combine(_root, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }
}
