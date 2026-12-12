using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The one SHA-256-of-a-file helper of the trust checks (#518): ComputeOrNull returns the lowercase hex hash of a
/// readable file and null for a path it cannot read.
/// </summary>
public sealed class FileSha256Tests : IDisposable
{
    private const string AbcSha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
    private const string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-file-sha256-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void AFileWithKnownBytes_ReturnsItsSha256()
    {
        string path = WriteFile("abc.txt", "abc"u8.ToArray());

        Assert.Equal(AbcSha256, FileSha256.ComputeOrNull(path));
    }

    [Fact]
    public void AnEmptyFile_ReturnsTheSha256OfEmptyInput()
    {
        string path = WriteFile("empty.txt", []);

        Assert.Equal(EmptySha256, FileSha256.ComputeOrNull(path));
    }

    [Fact]
    public void AMissingFile_ReturnsNull() =>
        Assert.Null(FileSha256.ComputeOrNull(Path.Combine(_root, "missing.txt")));

    [Fact]
    public void ADirectoryPath_ReturnsNull()
    {
        // File.OpenRead on a directory throws UnauthorizedAccessException.
        Assert.Null(FileSha256.ComputeOrNull(_root));
    }

    [Fact]
    public void TheResult_HasNoUppercaseHexDigit()
    {
        // The "abc" hash has letter digits (a-f), so an uppercase result would show here.
        string path = WriteFile("abc.txt", "abc"u8.ToArray());

        string? hash = FileSha256.ComputeOrNull(path);

        Assert.NotNull(hash);
        Assert.Equal(64, hash.Length);
        Assert.DoesNotContain(hash, static c => char.IsUpper(c));
        Assert.Equal(hash.ToLowerInvariant(), hash);
    }

    private string WriteFile(string name, byte[] bytes)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
