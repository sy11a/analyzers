using Sy11a.Catalog.Cli;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Catalog.Tests;

/// <summary>
/// The corpus archive (#911): a repository whose <c>.gitattributes</c> says <c>* filter=evil</c> and whose config defines a
/// smudge program that leaves a marker runs no program through <see cref="RepositoryExtractor.ExtractRepoAsync"/>, and the
/// blobs come out as stored. A driver name that holds <c>=</c> makes the extraction fail (non-zero exit, nothing extracted,
/// no program run). The control shows the plain <c>git archive</c> runs the smudge program. Real git, no network; Unix only.
/// The console is process wide, so the class shares its collection.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class RepositoryExtractorFilterDriverTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _temp.Dispose();

    // The smudge program leaves the marker and changes every line, so a blob that went through it differs from the stored one.
    private async Task<(string Repository, string Commit, string Marker)> CreateAsync()
    {
        (string repository, _) = await HostileRepository.CreateCommittedAsync(_temp.Path, "corpus", Token);
        await File.WriteAllTextAsync(Path.Combine(repository, ".gitattributes"), "* filter=evil\n", Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "add", ".gitattributes");
        _ = await HostileRepository.SetUpAsync(repository, Token, "commit", "--quiet", "-m", "attributes");
        string commit = await HostileRepository.SetUpAsync(repository, Token, "rev-parse", "HEAD");

        string marker = Path.Combine(_temp.Path, "smudge-ran");
        string script = Path.Combine(_temp.Path, "smudge.sh");
        await File.WriteAllTextAsync(script, "#!/bin/sh\ntouch '" + marker + "'\nsed 's/^/SMUDGED-/'\n", Token);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _ = await HostileRepository.SetUpAsync(repository, Token, "config", "filter.evil.smudge", script);
        return (repository, commit, marker);
    }

    private static async Task<(int ExitCode, string Error)> ExtractAsync(string repository, string commit, string copyRoot)
    {
        TextWriter previous = Console.Error;
        await using StringWriter error = new();
        Console.SetError(error);
        try
        {
            int exitCode = await RepositoryExtractor.ExtractRepoAsync(new CorpusRepositoryEntry(Name: "corpus", Path: repository), commit, copyRoot, gitDirectory: null, Token);
            return (exitCode, error.ToString());
        }
        finally
        {
            Console.SetError(previous);
        }
    }

    [Fact]
    public async Task Control_APlainArchiveRunsTheSmudgeProgramAsync()
    {
        (string repository, string commit, string marker) = await CreateAsync();

        FixtureGitRun run = await HostileRepository.RunAsync(repository, ["-C", repository, "archive", "--format=tar", commit], Token);

        Assert.True(File.Exists(marker), "the fixture is not hostile: " + run.Describe());
    }

    [Fact]
    public async Task ExtractRepoRunsNoSmudgeProgramAndExtractsTheBlobsAsStoredAsync()
    {
        (string repository, string commit, string marker) = await CreateAsync();
        string copyRoot = Directory.CreateDirectory(_temp.Combine("copy")).FullName;

        (int exitCode, string error) = await ExtractAsync(repository, commit, copyRoot);

        Assert.True(exitCode is 0, error);
        Assert.Equal("a\n", await File.ReadAllTextAsync(Path.Combine(copyRoot, "a.txt"), Token));
        Assert.Equal("b\n", await File.ReadAllTextAsync(Path.Combine(copyRoot, "b.txt"), Token));
        Assert.False(File.Exists(marker), "the corpus archive ran the smudge program");
    }

    [Fact]
    public async Task ADriverNameWithAnEqualsFailsTheExtractionAndStartsNoArchiveAsync()
    {
        (string repository, string commit, string marker) = await CreateAsync();
        string name = "evil.smudge=touch '" + marker + "' #";
        await File.AppendAllTextAsync(Path.Combine(repository, ".git", "config"), "[filter \"" + name + "\"]\n\tclean = true\n", Token);
        string copyRoot = Directory.CreateDirectory(_temp.Combine("copy")).FullName;

        (int exitCode, string error) = await ExtractAsync(repository, commit, copyRoot);

        Assert.True(exitCode is not 0, "the extraction went on: " + error);
        Assert.NotEmpty(error);
        Assert.Empty(Directory.GetFileSystemEntries(copyRoot));
        Assert.False(File.Exists(marker), "the corpus archive ran the program of the = name");
    }

    [Fact]
    public async Task ADriverNameThatIsNotValidUtf8FailsTheExtractionAndStartsNoArchiveAsync()
    {
        (string repository, _, string marker) = await CreateAsync();
        await File.WriteAllBytesAsync(Path.Combine(repository, ".gitattributes"), [.. "* filter="u8.ToArray(), 0xFF, (byte)'\n'], Token);
        _ = await HostileRepository.SetUpAsync(repository, Token, "add", ".gitattributes");
        _ = await HostileRepository.SetUpAsync(repository, Token, "commit", "--quiet", "-m", "bytes");
        string commit = await HostileRepository.SetUpAsync(repository, Token, "rev-parse", "HEAD");
        string script = Path.Combine(_temp.Path, "smudge.sh");
        byte[] section = [.. "[filter \""u8.ToArray(), 0xFF, .. System.Text.Encoding.UTF8.GetBytes("\"]\n\tsmudge = " + script + "\n")];
        await File.AppendAllBytesAsync(Path.Combine(repository, ".git", "config"), section, Token);
        string copyRoot = Directory.CreateDirectory(_temp.Combine("copy")).FullName;

        (int exitCode, string error) = await ExtractAsync(repository, commit, copyRoot);

        Assert.True(exitCode is not 0, "the extraction went on: " + error);
        Assert.Contains("not valid UTF-8", error, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(copyRoot));
        Assert.False(File.Exists(marker), "the corpus archive ran the driver of the non-UTF-8 name");
    }

    // The one seam for a git that cannot start: a driver name longer than the kernel's limit for one argument (128 KiB on
    // Linux) makes the -c setting too long to exec, so the archive start throws Win32Exception.
    [Fact]
    public async Task AnArchiveThatCannotStartReturnsNonZeroWithAMessageAsync()
    {
        (string repository, string commit, _) = await CreateAsync();
        string longName = new('n', 140_000);
        await File.AppendAllTextAsync(Path.Combine(repository, ".git", "config"), "[filter \"" + longName + "\"]\n\tclean = true\n", Token);
        string copyRoot = Directory.CreateDirectory(_temp.Combine("copy")).FullName;

        (int exitCode, string error) = await ExtractAsync(repository, commit, copyRoot);

        Assert.True(exitCode is not 0, "the extraction went on: " + error);
        Assert.Contains("could not start git", error, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(copyRoot));
    }
}
