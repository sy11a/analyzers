using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Tests;

namespace Sy11a.Deps.Tests;

/// <summary>
/// A directory under the temp path (which follows <c>TMPDIR</c>), removed on dispose: a git work tree with one empty commit, or
/// (<see cref="CreateNonRepository"/>) a plain directory, plus a <see cref="SideDirectory"/> outside it. No network.
/// </summary>
internal sealed class TempRepository : IDisposable
{
    private readonly string _base;

    private TempRepository(string baseDirectory)
    {
        _base = baseDirectory;
        WorkDirectory = Path.Combine(baseDirectory, "work");
        SideDirectory = Path.Combine(baseDirectory, "side");
        _ = Directory.CreateDirectory(WorkDirectory);
        _ = Directory.CreateDirectory(SideDirectory);
    }

    public string WorkDirectory { get; }

    /// <summary>
    /// A directory outside the work tree, for files the tests plant or expect.
    /// </summary>
    public string SideDirectory { get; }

    public string DefaultSarif => Path.Combine(WorkDirectory, "artifacts", "sy11a-deps", "check.sarif");

    public string ReportDirectory => Path.GetDirectoryName(DefaultSarif)!;

    /// <summary>
    /// Creates a directory under <see cref="SideDirectory"/> and returns its path.
    /// </summary>
    public string CreateSideDirectory(string name)
    {
        string path = Path.Combine(SideDirectory, name);
        _ = Directory.CreateDirectory(path);
        return path;
    }

    public static async Task<TempRepository> CreateAsync(CancellationToken cancellationToken)
    {
        TempRepository repository = CreateNonRepository();
        System.Diagnostics.ProcessStartInfo startInfo = ChildProcess.StartInfo("git", repository.WorkDirectory, ["init", "--quiet"]);
        GitEnvironment.ApplyEnvironment(startInfo, repository.WorkDirectory);
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        (int exitCode, _, string error) = await ChildProcess.RunToEndAsync(startInfo, "git init", TierTimeout.CommandBound, cancellationToken);
        Assert.True(exitCode is 0, "git init failed: " + error);

        // One empty commit, so that HEAD names a commit: `check` reads the head from git objects.
        _ = await GitCli.RunAsync(repository.WorkDirectory, cancellationToken, "commit", "--quiet", "--allow-empty", "-m", "initial");
        return repository;
    }

    public static TempRepository CreateNonRepository()
        => new(Path.Combine(Path.GetTempPath(), "sy11a-deps-test-" + Guid.NewGuid().ToString("N")));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_base, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
