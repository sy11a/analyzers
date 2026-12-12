using System.Diagnostics;
using System.Globalization;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Tests;

namespace Sy11a.Git.Tests;

/// <summary>
/// A fixture repository built by the test: a work tree with scripted commits (fixed author and committer, dates that
/// advance a minute per git call) and a bare repository as <c>origin</c>, so that "pushed" is real. Lives under the temp path
/// (which follows <c>TMPDIR</c>) and is removed on dispose. No test touches the network: the remote is a local path.
/// </summary>
internal sealed class GitFixture : IDisposable
{
    private static readonly DateTimeOffset _firstCommit = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly string _root;
    private int _clock;

    private GitFixture(string root, string branch)
    {
        _root = root;
        DefaultBranch = branch;
        WorkDirectory = Path.Combine(root, "work");
        OriginDirectory = Path.Combine(root, "origin.git");
    }

    public string DefaultBranch { get; }

    public string WorkDirectory { get; }

    public string OriginDirectory { get; }

    /// <summary>
    /// Where <c>sy11a-git check</c> writes its SARIF report when no <c>--output</c> is given.
    /// </summary>
    public string DefaultSarif => Path.Combine(WorkDirectory, "artifacts", "sy11a-git", "check.sarif");

    /// <summary>
    /// A directory outside the fixture repository for files the tests write (stubs, bodies).
    /// </summary>
    public string SideDirectory => Path.Combine(_root, "side");

    /// <summary>
    /// A repository with one commit on <paramref name="defaultBranch"/>; with <paramref name="withOrigin"/> that branch is
    /// pushed to a bare <c>origin</c>, which makes <c>origin/&lt;branch&gt;</c> exist.
    /// </summary>
    public static async Task<GitFixture> CreateAsync(string defaultBranch, bool withOrigin, CancellationToken cancellationToken)
    {
        string root = Path.Combine(Path.GetTempPath(), "sy11a-git-test-" + Guid.NewGuid().ToString("N"));
        GitFixture fixture = new(root, defaultBranch);
        _ = Directory.CreateDirectory(fixture.WorkDirectory);
        _ = Directory.CreateDirectory(fixture.SideDirectory);
        _ = await fixture.GitAsync(cancellationToken, "init", "--quiet", "-b", defaultBranch);
        _ = await fixture.CommitFileAsync("README.md", "root\n", "chore: root", cancellationToken);
        if (withOrigin)
        {
            _ = await fixture.GitAsync(cancellationToken, "init", "--quiet", "--bare", "-b", defaultBranch, fixture.OriginDirectory);
            _ = await fixture.GitAsync(cancellationToken, "remote", "add", "origin", fixture.OriginDirectory);
            _ = await fixture.GitAsync(cancellationToken, "push", "--quiet", "origin", defaultBranch);
        }

        return fixture;
    }

    /// <summary>
    /// A repository whose <c>master</c> is pushed to <c>origin</c>, switched to a new branch <c>feature/x</c> with no commit of
    /// its own yet.
    /// </summary>
    public static async Task<GitFixture> FeatureBranchAsync(CancellationToken cancellationToken)
    {
        GitFixture fixture = await CreateAsync("master", withOrigin: true, cancellationToken);
        _ = await fixture.GitAsync(cancellationToken, "switch", "--quiet", "-c", "feature/x");
        return fixture;
    }

    /// <summary>
    /// <see cref="FeatureBranchAsync"/> with one commit of its own on <c>feature/x</c> (<c>src/a.txt</c>, <c>feat: add a</c>): the
    /// arrange every CLI test of the gate starts from.
    /// </summary>
    public static async Task<GitFixture> FeatureBranchWithCommitAsync(CancellationToken cancellationToken)
    {
        GitFixture fixture = await FeatureBranchAsync(cancellationToken);
        _ = await fixture.CommitFileAsync("src/a.txt", "a\n", "feat: add a", cancellationToken);
        return fixture;
    }

    /// <summary>
    /// The full path of a file in the work tree, for a test that writes it without committing it; the directories on the way
    /// are created.
    /// </summary>
    public string CreatedPath(string relativePath)
    {
        string path = Path.Combine(WorkDirectory, relativePath);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    /// <summary>
    /// Writes the file, commits it with the message and returns the new commit's sha.
    /// </summary>
    public async Task<string> CommitFileAsync(string path, string content, string message, CancellationToken cancellationToken)
    {
        string full = Path.Combine(WorkDirectory, path);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllTextAsync(full, content, cancellationToken);
        _ = await GitAsync(cancellationToken, "add", "--", path);
        return await CommitAsync(message, cancellationToken);
    }

    /// <summary>
    /// Commits what is staged and returns the new commit's sha.
    /// </summary>
    public async Task<string> CommitAsync(string message, CancellationToken cancellationToken)
    {
        _ = await GitAsync(cancellationToken, "commit", "--quiet", "--allow-empty", "-m", message);
        return (await GitAsync(cancellationToken, "rev-parse", "HEAD")).Trim();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Runs git in the work tree and returns what it printed; a non-zero exit fails the test with git's own words.
    /// </summary>
    public async Task<string> GitAsync(CancellationToken cancellationToken, params string[] arguments)
    {
        ProcessStartInfo startInfo = ChildProcess.StartInfo("git", WorkDirectory, arguments);
        GitEnvironment.ApplyEnvironment(startInfo, WorkDirectory);

        // The fixture pushes to its local origin, a file transport: the gate's protocol lock is not the fixture's.
        _ = startInfo.Environment.Remove("GIT_ALLOW_PROTOCOL");
        _ = startInfo.Environment.Remove("GIT_PROTOCOL_FROM_USER");

        // No user or system configuration (signing, hooks, templates): the fixture is the same on every machine.
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        string when = _firstCommit.AddMinutes(_clock++).ToString("o", CultureInfo.InvariantCulture);
        startInfo.Environment["GIT_AUTHOR_NAME"] = "Test Author";
        startInfo.Environment["GIT_AUTHOR_EMAIL"] = "author@example.invalid";
        startInfo.Environment["GIT_AUTHOR_DATE"] = when;
        startInfo.Environment["GIT_COMMITTER_NAME"] = "Test Committer";
        startInfo.Environment["GIT_COMMITTER_EMAIL"] = "committer@example.invalid";
        startInfo.Environment["GIT_COMMITTER_DATE"] = when;

        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(
            startInfo,
            "git " + string.Join(' ', arguments),
            TierTimeout.CommandBound,
            cancellationToken);
        Assert.True(exitCode is 0, string.Create(CultureInfo.InvariantCulture, $"git {string.Join(' ', arguments)} exited {exitCode}: {error}"));
        return output;
    }
}
