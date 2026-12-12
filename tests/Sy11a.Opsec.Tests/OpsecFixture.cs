using System.Text;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// One fixture of the gate: a real git repository under a temp directory of its own, and the protected list in ANOTHER temp
/// directory (case 0013 R-040: the list is written by the test, outside the fixture repository). Every fragment is invented.
/// Both directories are removed on dispose.
/// </summary>
internal sealed class OpsecFixture : IDisposable
{
    private readonly string _repositoryBase;

    private OpsecFixture(string repositoryBase, string repository, string side)
    {
        _repositoryBase = repositoryBase;
        Repository = repository;
        SideDirectory = side;
        ListPath = Path.Combine(side, "protected.txt");
    }

    /// <summary>
    /// The work tree of the fixture repository.
    /// </summary>
    public string Repository { get; }

    /// <summary>
    /// The directory outside the repository the list (and anything else that must never be repository content) lives in.
    /// </summary>
    public string SideDirectory { get; }

    /// <summary>
    /// The protected list of the fixture: <see cref="WriteList"/> writes it.
    /// </summary>
    public string ListPath { get; }

    /// <summary>
    /// The SARIF file a run writes when no <c>--output</c> is given.
    /// </summary>
    public string DefaultSarif => Path.Combine(Repository, "artifacts", "sy11a-opsec", "check.sarif");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// A repository with one commit (<c>README.md</c>, clean) and the list holding <paramref name="listLines"/>, one per line.
    /// </summary>
    public static async Task<OpsecFixture> CreateAsync(params string[] listLines)
    {
        OpsecFixture fixture = await CreateNamedAsync("work");
        if (listLines.Length > 0)
        {
            fixture.WriteList(listLines);
        }

        return fixture;
    }

    /// <summary>
    /// <see cref="CreateAsync"/> with the work tree's own directory named <paramref name="repositoryName"/>: the leak rows
    /// name it after a fragment, the way a checkout of a client's repository is often named.
    /// </summary>
    public static async Task<OpsecFixture> CreateNamedAsync(string repositoryName, params string[] listLines)
    {
        string repositoryBase = Directory.CreateTempSubdirectory("sy11a-opsec-repo-").FullName;
        string side = Directory.CreateTempSubdirectory("sy11a-opsec-list-").FullName;
        string repository = await RealGit.InitAsync(repositoryBase, repositoryName, Token);
        OpsecFixture fixture = new(repositoryBase, repository, side);
        fixture.Write("README.md", "a clean readme\n");
        _ = await RealGit.CommitAllAsync(repository, Token, "root");
        if (listLines.Length > 0)
        {
            fixture.WriteList(listLines);
        }

        return fixture;
    }

    public void WriteList(params string[] lines)
        => File.WriteAllText(ListPath, string.Concat(lines.Select(static line => line + "\n")), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    public void Write(string path, string text) => RealGit.Write(Repository, path, text);

    public void WriteBytes(string path, byte[] bytes) => RealGit.WriteBytes(Repository, path, bytes);

    public string FullPath(string path) => Path.Combine(Repository, path);

    public async Task GitAsync(params string[] arguments) => _ = await RealGit.RunAsync(Repository, Token, arguments);

    /// <summary>
    /// Writes the file and stages it, without a commit.
    /// </summary>
    public async Task StageAsync(string path, string text)
    {
        Write(path, text);
        _ = await RealGit.RunAsync(Repository, Token, "add", "--", path);
    }

    public async Task CommitAllAsync() => _ = await RealGit.CommitAllAsync(Repository, Token);

    /// <summary>
    /// Writes every file and commits them all.
    /// </summary>
    public async Task CommitAsync(params (string Path, string Text)[] files)
    {
        foreach ((string path, string text) in files)
        {
            Write(path, text);
        }

        _ = await RealGit.CommitAllAsync(Repository, Token);
    }

    /// <summary>
    /// Runs the tool in the repository with the fixture's list, asserts the exit code, and answers the run with the report
    /// it wrote at the default path.
    /// </summary>
    public async Task<OpsecResult> CheckAsync(int expectedExit, params string[] arguments)
    {
        OpsecRun run = await OpsecTool.RunAsync(Repository, ListPath, arguments);
        Assert.True(run.ExitCode == expectedExit, run.Describe());
        return new OpsecResult(run, DefaultSarif);
    }

    public void Dispose()
    {
        RemoveQuietly(_repositoryBase);
        RemoveQuietly(SideDirectory);
    }

    private static void RemoveQuietly(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
