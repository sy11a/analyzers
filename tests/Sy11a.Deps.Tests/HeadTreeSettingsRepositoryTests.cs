using Sy11a.Gate.GitProcess;
using Sy11a.Gate.Settings;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The one head-tree settings reader both gates share (issue #975), against real repositories: the settings file of a commit and
/// the paths that commit tracks, read through the gate's object reads. The listing-carrying read answers from the listing the
/// caller holds, the commit-listing read lists the commit itself, and the two agree on the same tree. One test plants a git that
/// fails the read of the settings blob and nothing else, and that changes the PATH of this process: the class shares the
/// collection that nothing runs beside.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class HeadTreeSettingsRepositoryTests
{
    private const string SettingsFile = "sy11a-analyzers.json";

    // The cap of the settings file blob: 1 MiB, far past any honest settings file.
    private const int SettingsFileCapBytes = 1_048_576;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_settings_file_text_is_what_the_commit_holdsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, (SettingsFile, "{ \"schemaVersion\": 1 }"));

        string commit = await RepositoryFiles.HeadAsync(repository, Token);

        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(repository.WorkDirectory, commit, Token);

        Assert.False(read.HasProblem);
        Assert.Equal("{ \"schemaVersion\": 1 }", read.Repository.ReadSettingsFile());
    }

    [Fact]
    public async Task A_commit_without_the_settings_file_gives_the_defaultsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("README.md", "hello\n"));

        string commit = await RepositoryFiles.HeadAsync(repository, Token);

        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(repository.WorkDirectory, commit, Token);

        Assert.False(read.HasProblem);
        Assert.Null(read.Repository.ReadSettingsFile());
    }

    [Fact]
    public async Task The_listing_carrying_read_and_the_commit_listing_read_agree_on_the_same_treeAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            (SettingsFile, "{ \"schemaVersion\": 1 }"),
            ("src/a.txt", "a\n"),
            ("docs/rules/b.md", "b\n"));

        string commit = await RepositoryFiles.HeadAsync(repository, Token);
        IReadOnlyList<GitTreeEntry> entries = await GitObjects.ListTreeAsync(repository.WorkDirectory, commit, 1_000_000, Token);

        HeadTreeSettingsResult listed = await HeadTreeSettingsRepository.ReadAsync(repository.WorkDirectory, entries, Token);
        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(repository.WorkDirectory, commit, Token);

        Assert.False(listed.HasProblem);
        Assert.False(read.HasProblem);
        Assert.Equal(listed.Repository.ReadSettingsFile(), read.Repository.ReadSettingsFile());
        foreach (string path in new[] { SettingsFile, "src/a.txt", "src", "docs/rules/b.md", "docs/rules", "docs", "README.md" })
        {
            Assert.Equal(listed.Repository.Exists(path), read.Repository.Exists(path));
        }
    }

    [Fact]
    public async Task A_settings_file_of_the_cap_is_readAsync()
    {
        byte[] bytes = new byte[SettingsFileCapBytes];
        Array.Fill(bytes, (byte)'x');
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        RepositoryFiles.WriteBytes(repository, SettingsFile, bytes);
        await RepositoryFiles.CommitAsync(repository, "change", Token);
        string commit = await RepositoryFiles.HeadAsync(repository, Token);

        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(repository.WorkDirectory, commit, Token);

        Assert.False(read.HasProblem);
        Assert.Equal(SettingsFileCapBytes, read.Repository!.ReadSettingsFile()!.Length);
    }

    [Fact]
    public async Task A_settings_file_over_the_cap_is_the_problem_message_that_names_the_capAsync()
    {
        byte[] bytes = new byte[SettingsFileCapBytes + 1];
        Array.Fill(bytes, (byte)'x');
        using TempRepository repository = await TempRepository.CreateAsync(Token);
        RepositoryFiles.WriteBytes(repository, SettingsFile, bytes);
        await RepositoryFiles.CommitAsync(repository, "change", Token);
        string commit = await RepositoryFiles.HeadAsync(repository, Token);

        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(repository.WorkDirectory, commit, Token);

        Assert.True(read.HasProblem);
        Assert.Null(read.Repository);
        Assert.Contains("over the limit of 1048576 bytes", read.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_settings_file_whose_blob_git_cannot_read_is_the_problem_messageAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fake git is a POSIX shell script");
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, (SettingsFile, "{ \"schemaVersion\": 1 }"));
        string commit = await RepositoryFiles.HeadAsync(repository, Token);
        string blob = (await GitCli.RunAsync(repository.WorkDirectory, Token, "rev-parse", "HEAD:" + SettingsFile)).Trim();
        string bin = await PlantGitThatFailsTheBlobAsync(repository, blob);

        // The git of the read is the fake, and the fake fails the read of the one blob: the listing of the tree succeeds, so
        // the read of the settings file is the first failure and the problem message names that read.
        string? savedPath = Environment.GetEnvironmentVariable("PATH");
        HeadTreeSettingsResult read;
        try
        {
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + savedPath);
            OwnershipReadSeam.SetRootOwned();
            read = await HeadTreeSettingsRepository.ReadAsync(repository.WorkDirectory, commit, Token);
        }
        finally
        {
            OwnershipReadSeam.Reset();
            Environment.SetEnvironmentVariable("PATH", savedPath);
        }

        Assert.True(read.HasProblem);
        Assert.Null(read.Repository);
        Assert.Contains("git cat-file blob " + blob, read.Problem, StringComparison.Ordinal);
        Assert.Contains("failed (exit", read.Problem, StringComparison.Ordinal);
    }

    // A git that answers every command with the real git but the read of the one blob: it fails that read and nothing else,
    // so a listing that would fail on its own stays a listing that succeeds. The script is planted outside the work tree, so
    // the gate's own rules let the PATH entry that holds it be searched.
    private static async Task<string> PlantGitThatFailsTheBlobAsync(TempRepository repository, string blob)
    {
        string? realGit = GitExecutable.Resolve(repository.WorkDirectory);
        Assert.NotNull(realGit);
        string bin = repository.CreateSideDirectory("bin");
        string fake = Path.Combine(bin, "git");
        await File.WriteAllTextAsync(
            fake,
            "#!/bin/sh\n" +
            "case \" $* \" in\n" +
            "  *\" cat-file blob " + blob + " \"*) echo 'fatal: the blob cannot be read' >&2; exit 128;;\n" +
            "esac\n" +
            "exec '" + realGit + "' \"$@\"\n",
            Token);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return bin;
    }
}
