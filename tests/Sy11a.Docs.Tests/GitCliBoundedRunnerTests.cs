using System.Globalization;
using System.Runtime.InteropServices;
using Sy11a.Docs.Repository;
using Sy11a.Gate.ProcessTests;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The docs gate's git client runs its single-shot calls on the gate's bounded runner (N13 slice A, #1222): a refusal of the
/// runner (<see cref="Sy11a.Gate.GitProcess.GitReadException"/>) is the <see cref="GitCliException"/> of the client with the
/// arguments as given, a non-zero exit keeps its code and its stderr (with the runner's truncation note), and the arguments
/// reach git one by one after the runner's own pairs. Seen through a stand-in <c>git</c> on the <c>PATH</c>. The <c>PATH</c>
/// is process wide and is put back. POSIX shell only.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class GitCliBoundedRunnerTests : IDisposable
{
    private readonly string? _path = Environment.GetEnvironmentVariable("PATH");

    private readonly string _base = Directory.CreateTempSubdirectory("sy11a-docs-gitcli-bounded-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        OwnershipReadSeam.Reset();
        Environment.SetEnvironmentVariable("PATH", _path);
        PlantedGit.RemoveQuietly(_base);
    }

    // The stand-in is the only entry of the PATH, answered as root-owned when `rootOwned`, refused as the user-owned
    // script it is when not.
    private async Task<GitCli> PlantAsync(string script, bool rootOwned)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the stand-in git is a POSIX shell script");
        string repository = PlantedGit.CreateRepository(_base);
        string bin = Path.Combine(_base, "bin");
        _ = await PlantedGit.PlantAsync(bin, script, Token);
        Environment.SetEnvironmentVariable("PATH", bin);
        if (rootOwned)
        {
            OwnershipReadSeam.SetRootOwned();
        }

        return new GitCli(repository);
    }

    [Fact]
    public async Task ARefusedGit_ThrowsAGitCliExceptionWithTheArgumentsAsGivenAndNoExitCodeAsync()
    {
        string[] arguments = ["ls-files", "-z", "--", "a file.md"];
        GitCli git = await PlantAsync("#!/bin/sh\necho started\n", rootOwned: false);

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(async () => await git.RunAsync(arguments, Token));

        Assert.Null(exception.ExitCode);
        Assert.Equal(arguments, exception.Arguments, StringComparer.Ordinal);
        Assert.NotNull(exception.InnerException);
    }

    [Fact]
    public async Task AFailingGit_KeepsItsExitCodeAndItsStandardErrorAsync()
    {
        GitCli git = await PlantAsync("#!/bin/sh\necho boom >&2\nexit 3\n", rootOwned: true);

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(async () => await git.RunAsync(["rev-parse", "HEAD"], Token));

        Assert.Equal(3, exception.ExitCode);
        Assert.Equal(["rev-parse", "HEAD"], exception.Arguments, StringComparer.Ordinal);
        Assert.Contains("boom", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailingGitWithMoreThan64KiBOfStandardError_CarriesTheTruncationNoteAsync()
    {
        GitCli git = await PlantAsync("#!/bin/sh\nPATH=/usr/bin:/bin:/usr/sbin\nexport PATH\nhead -c 200000 /dev/zero | tr '\\0' w >&2\nexit 1\n", rootOwned: true);

        GitCliException exception = await Assert.ThrowsAsync<GitCliException>(async () => await git.RunBytesAsync(["rev-parse", "HEAD"], Token));

        Assert.Equal(1, exception.ExitCode);
        Assert.Contains("[stderr truncated at 65536 bytes]", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheArgumentsReachGitOneByOneAfterTheRunnersOwnPairsAndTheAnswerIsItsStdoutAsync()
    {
        string[] arguments = ["ls-files", "-z", "--", "a file with spaces.md", "-dash"];
        GitCli git = await PlantAsync("#!/bin/sh\nprintf 'ARG=%s\\n' \"$@\"\n", rootOwned: true);

        string output = await git.RunAsync(arguments, Token);

        string[] seen = [.. output.Split('\n').Where(line => line.StartsWith("ARG=", StringComparison.Ordinal)).Select(line => line["ARG=".Length..])];
        Assert.Equal(arguments, seen[^arguments.Length..], StringComparer.Ordinal);
        Assert.Contains("protocol.allow=never", seen, StringComparer.Ordinal);
    }

    [Fact]
    public async Task TheBytesAnswerIsTheRawStdoutAsync()
    {
        GitCli git = await PlantAsync("#!/bin/sh\nprintf 'a\\000b'\n", rootOwned: true);

        ReadOnlyMemory<byte> bytes = await git.RunBytesAsync(["cat-file", "blob", "x"], Token);

        Assert.Equal([(byte)'a', 0, (byte)'b'], bytes.ToArray());
    }

    // #1282 (m9): the answer is taken from the runner's buffer instead of copied; it is the stdout exactly - its length
    // too - whether the buffer the runner grew is the answer's length or longer.
    [Theory]
    [InlineData(1)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(4096)]
    [InlineData(65_537)]
    [InlineData(300_000)]
    public async Task TheBytesAnswerIsTheStdoutExactly_AtAnyLengthAsync(int length)
    {
        GitCli git = await PlantAsync(
            string.Create(CultureInfo.InvariantCulture, $"#!/bin/sh\nPATH=/usr/bin:/bin:/usr/sbin\nexport PATH\nhead -c {length} /dev/zero | tr '\\0' q\nprintf z\n"),
            rootOwned: true);

        byte[] bytes = (await git.RunBytesAsync(["cat-file", "blob", "x"], Token)).ToArray();

        Assert.Equal(length + 1, bytes.Length);
        Assert.All(bytes[..length], static b => Assert.Equal((byte)'q', b));
        Assert.Equal((byte)'z', bytes[^1]);
    }

    // Each call hands over a buffer of its own: a second answer does not share the first one's memory.
    [Fact]
    public async Task TwoCalls_AnswerBuffersOfTheirOwnAsync()
    {
        GitCli git = await PlantAsync("#!/bin/sh\nprintf abc\n", rootOwned: true);

        ReadOnlyMemory<byte> first = await git.RunBytesAsync(["cat-file", "blob", "x"], Token);
        ReadOnlyMemory<byte> second = await git.RunBytesAsync(["cat-file", "blob", "x"], Token);

        Assert.True(MemoryMarshal.TryGetArray(first, out ArraySegment<byte> firstBuffer));
        Assert.True(MemoryMarshal.TryGetArray(second, out ArraySegment<byte> secondBuffer));
        Assert.NotSame(firstBuffer.Array, secondBuffer.Array);
        firstBuffer.Array![0] = (byte)'X';
        Assert.Equal("abc"u8.ToArray(), second.ToArray());
    }

    // Opus batch 92985711 minor 1: the answer is the runner's own buffer, never a copy, even where the buffer the runner
    // grew holds room behind the answer - the memory names the answer's exact length instead of copying it out.
    [Fact]
    public async Task TheBytesAnswer_IsTheRunnersBuffer_CutToTheAnswersLength_NotACopyAsync()
    {
        GitCli git = await PlantAsync("#!/bin/sh\nprintf abc\n", rootOwned: true);

        ReadOnlyMemory<byte> bytes = await git.RunBytesAsync(["cat-file", "blob", "x"], Token);

        Assert.True(MemoryMarshal.TryGetArray(bytes, out ArraySegment<byte> buffer));
        Assert.Equal((0, 3), (buffer.Offset, buffer.Count));
        Assert.True(buffer.Array!.Length > 3, "a buffer of the answer's exact length is a copy of the runner's grown buffer");
        Assert.Equal("abc"u8.ToArray(), bytes.ToArray());
    }
}
