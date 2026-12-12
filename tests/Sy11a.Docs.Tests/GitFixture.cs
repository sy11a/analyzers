using System.Diagnostics;
using System.Globalization;
using Sy11a.Docs.Repository;
using Sy11a.Lint.Tests;

namespace Sy11a.Docs.Tests;

/// <summary>
/// A real git repository in a temporary directory outside any other repository (case 0009 test strategy): files are written and
/// staged, and index entries can be set with an explicit mode, so a symbolic-link entry exists whatever the disk holds.
/// </summary>
internal sealed class GitFixture : IDisposable
{
    // Variables of an outer git (a hook, a worktree) that would redirect the git calls of the fixture to another repository.
    private static readonly string[] _redirectingVariables = ["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY", "GIT_NAMESPACE"];

    private readonly TempDirectory _repository = new();
    private readonly TempDirectory _scratch = new();
    private int _blobCount;

    private GitFixture()
    {
    }

    /// <summary>
    /// The root of the working tree.
    /// </summary>
    public string Root => _repository.Path;

    /// <summary>
    /// The working tree holds no <c>artifacts</c> directory: the run wrote nothing.
    /// </summary>
    public void AssertNoArtifacts() => Assert.False(Directory.Exists(System.IO.Path.Combine(Root, "artifacts")));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// <c>git init</c> with a fixed user and the shape of a clone made with <c>core.symlinks=false</c>.
    /// </summary>
    public static async Task<GitFixture> CreateAsync()
    {
        GitFixture fixture = new();
        try
        {
            _ = await fixture.GitAsync("init", "-q", "-b", "main");
            foreach ((string key, string value) in new[]
            {
                ("user.name", "sy11a-test"),
                ("user.email", "sy11a-test@example.invalid"),
                ("core.symlinks", "false"),
                ("core.autocrlf", "false"),
                ("commit.gpgsign", "false"),
            })
            {
                _ = await fixture.GitAsync("config", key, value);
            }
        }
        catch (Exception)
        {
            fixture.Dispose();
            throw;
        }

        return fixture;
    }

    /// <summary>
    /// The scenario S-1 repository: a tracked <c>AGENTS.md</c> and a <c>CLAUDE.md</c> that the index holds as a symbolic link to it
    /// while the disk holds a nine byte regular file (the shape of a clone made with <c>core.symlinks=false</c>).
    /// </summary>
    public static async Task<GitFixture> CreateWithClaudePointerAsync()
    {
        GitFixture fixture = await CreateAsync();
        try
        {
            await fixture.TrackAllAsync("AGENTS.md=# Agents\n");
            _ = await fixture.TrackAsAsync("120000", "CLAUDE.md", "AGENTS.md");
            _ = fixture.Write("CLAUDE.md", "AGENTS.md");
        }
        catch (Exception)
        {
            fixture.Dispose();
            throw;
        }

        return fixture;
    }

    /// <summary>
    /// A repository that tracks each regular file entry (see <see cref="TrackAllAsync"/>).
    /// </summary>
    public static async Task<GitFixture> CreateTrackingAsync(params string[] entries)
    {
        GitFixture fixture = await CreateAsync();
        try
        {
            await fixture.TrackAllAsync(entries);
        }
        catch (Exception)
        {
            fixture.Dispose();
            throw;
        }

        return fixture;
    }

    /// <summary>
    /// The snapshot of the repository as it stands, with the listing of the files below the directory links built the way the run builds it.
    /// </summary>
    public async Task<RepositorySnapshot> SnapshotAsync()
    {
        RepositorySnapshot snapshot = await RepositorySnapshot.LoadAsync(Root, Token);
        await snapshot.LoadLinkedAsync(Token);
        return snapshot;
    }

    /// <summary>
    /// Tracks each <c>path=content</c> entry in order: written to the working tree and staged as a regular file.
    /// An entry with another mode is set with <see cref="TrackAsAsync"/>.
    /// </summary>
    public async Task TrackAllAsync(params string[] entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (string[] pathAndContent in entries.Select(entry => entry.Split('=', 2)))
        {
            await TrackAsync(pathAndContent[0], pathAndContent[1]);
        }
    }

    /// <summary>
    /// Writes each <c>path=content</c> entry in the working tree, not staged.
    /// </summary>
    public void WriteAll(params string[] entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (string[] pathAndContent in entries.Select(entry => entry.Split('=', 2)))
        {
            _ = Write(pathAndContent[0], pathAndContent[1]);
        }
    }

    /// <summary>
    /// Writes a file in the working tree (not staged) and returns its full path.
    /// </summary>
    public string Write(string path, string content) => _repository.WriteFile(path, content);

    /// <summary>
    /// Writes the file and stages it with the mode git gives a regular file.
    /// </summary>
    public async Task TrackAsync(string path, string content)
    {
        _ = Write(path, content);
        _ = await GitAsync("add", "--", path);
    }

    /// <summary>
    /// Sets the index entry of <paramref name="path"/> to <paramref name="mode"/> over a blob that holds <paramref name="blobContent"/>,
    /// whatever the disk holds there. Returns the object id of the blob.
    /// </summary>
    public async Task<string> TrackAsAsync(string mode, string path, string blobContent)
    {
        string objectId = await WriteBlobAsync(blobContent);
        _ = await GitAsync("update-index", "--add", "--cacheinfo", mode + "," + objectId + "," + path);
        return objectId;
    }

    /// <summary>
    /// Replaces the index with one hand-written version 2 entry (a regular file over a blob that holds <paramref name="blobContent"/>) for a
    /// path that git itself refuses to add (<c>..</c>, <c>.</c> or empty segments, a rooted path). Git still lists such an entry.
    /// </summary>
    public async Task WriteRawIndexEntryAsync(string path, string blobContent)
    {
        string objectId = await WriteBlobAsync(blobContent);
        byte[] name = System.Text.Encoding.UTF8.GetBytes(path);
        List<byte> index = [.. "DIRC"u8];
        AddBigEndian(index, 2);
        AddBigEndian(index, 1);
        int entryStart = index.Count;
        foreach (uint field in new uint[] { 0, 0, 0, 0, 0, 0, 0x81A4, 0, 0, (uint)blobContent.Length })
        {
            AddBigEndian(index, field);
        }

        index.AddRange(Convert.FromHexString(objectId));
        index.Add((byte)(name.Length >> 8));
        index.Add((byte)(name.Length & 0xFF));
        index.AddRange(name);
        int padding = (8 - ((index.Count - entryStart) % 8)) % 8;
        index.AddRange(new byte[padding is 0 ? 8 : padding]);

        // The trailer is the checksum of the index; all zeros means "not computed", which git (2.40 and later) accepts on read.
        index.AddRange(new byte[20]);
        await File.WriteAllBytesAsync(System.IO.Path.Combine(Root, ".git", "index"), [.. index], Token);
    }

    /// <summary>
    /// Runs git in the working tree and returns its stdout; a non-zero exit fails the test with what git said.
    /// </summary>
    public async Task<string> GitAsync(params string[] arguments)
    {
        ProcessStartInfo startInfo = GitStartInfo(arguments);
        string commandLine = "git " + string.Join(' ', arguments);
        (int exitCode, string output, string error) = await ChildProcess.RunToEndAsync(startInfo, commandLine, TierTimeout.CommandBound, Token);
        Assert.True(exitCode is 0, commandLine + " exited " + exitCode.ToString(CultureInfo.InvariantCulture) + ": " + error);
        return output;
    }

    /// <summary>
    /// Sets many index entries with one <c>git update-index --index-info</c> call: each entry is a mode, an object id that exists and a path.
    /// For fixtures of many files, where one <c>git add</c> per file is too slow.
    /// </summary>
    public async Task TrackIndexEntriesAsync(IEnumerable<(string Mode, string ObjectId, string Path)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ProcessStartInfo startInfo = GitStartInfo(["update-index", "--add", "--index-info"]);
        startInfo.RedirectStandardInput = true;
        const string commandLine = "git update-index --add --index-info";
        (int exitCode, _, string error) = await ChildProcess.RunToEndAsync(
            startInfo,
            commandLine,
            TierTimeout.CommandBound,
            Token,
            async process =>
            {
                _ = process.Start();
                foreach ((string mode, string objectId, string path) in entries)
                {
                    await process.StandardInput.WriteAsync($"{mode} {objectId}\t{path}\n", Token);
                }

                process.StandardInput.Close();
                return Stream.Null;
            });
        Assert.True(exitCode is 0, commandLine + " exited " + exitCode.ToString(CultureInfo.InvariantCulture) + ": " + error);
    }

    private ProcessStartInfo GitStartInfo(string[] arguments)
    {
        ProcessStartInfo startInfo = ChildProcess.StartInfo("git", Root, arguments);
        foreach (string variable in _redirectingVariables)
        {
            _ = startInfo.Environment.Remove(variable);
        }

        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = _scratch.WriteFile("gitconfig", string.Empty);
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        return startInfo;
    }

    /// <summary>
    /// Writes a blob that holds <paramref name="content"/> and returns its object id.
    /// </summary>
    public async Task<string> WriteBlobAsync(string content)
    {
        string blobFile = _scratch.WriteFile("blob-" + (++_blobCount).ToString(CultureInfo.InvariantCulture), content);
        return (await GitAsync("hash-object", "-w", "--no-filters", blobFile)).Trim();
    }

    private static void AddBigEndian(List<byte> bytes, uint value)
    {
        bytes.Add((byte)(value >> 24));
        bytes.Add((byte)((value >> 16) & 0xFF));
        bytes.Add((byte)((value >> 8) & 0xFF));
        bytes.Add((byte)(value & 0xFF));
    }

    public void Dispose()
    {
        _repository.Dispose();
        _scratch.Dispose();
    }
}
