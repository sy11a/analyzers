using System.Runtime.Versioning;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The path-based read of the load result (#1369 S2b, <see cref="LoadResultFile.ReadByPath"/>), the one the platforms without
/// the descriptor read use (ruling Q1): a regular file is read whole; a missing file, a link, a directory, a file past
/// <see cref="LoadResultBounds.MaxFileBytes"/> and a file that cannot be read are each refused SY-SANDBOX with the reason.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class LoadResultFileByPathTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string ResultPath => _temp.Combine("load-result-0.json");

    [Fact]
    public void ARegularFile_IsReadWhole()
    {
        File.WriteAllText(ResultPath, "{\"schema\":1}");

        Assert.Equal("{\"schema\":1}"u8.ToArray(), LoadResultFile.ReadByPath(ResultPath));
    }

    [Fact]
    public void AMissingFile_IsRefused()
        => AssertRefused(ResultPath, $"the result file {ResultPath} is missing or not a regular file");

    [Fact]
    public void ALink_IsRefused()
    {
        string real = _temp.WriteFile("real.json", "{}");
        _ = File.CreateSymbolicLink(ResultPath, real);

        AssertRefused(ResultPath, $"the result file {ResultPath} is missing or not a regular file");
    }

    [Fact]
    public void ADirectory_IsRefused()
    {
        _ = Directory.CreateDirectory(ResultPath);

        AssertRefused(ResultPath, $"the result file {ResultPath} is missing or not a regular file");
    }

    // One byte past the bound is refused from the file's length, before any byte is read (the file is sparse).
    [Fact]
    public void AFilePastTheBound_IsRefusedBeforeItIsRead()
    {
        using (FileStream stream = new(ResultPath, FileMode.CreateNew, FileAccess.Write))
        {
            stream.SetLength(LoadResultBounds.MaxFileBytes + 1);
        }

        AssertRefused(ResultPath, "the result file is past the 134217728-byte bound");
    }

    [Fact]
    public void AFileThatCannotBeRead_IsRefusedWithTheReason()
    {
        File.WriteAllText(ResultPath, "{}");
        File.SetUnixFileMode(ResultPath, UnixFileMode.None);
        try
        {
            Assert.SkipWhen(CanOpen(ResultPath), "the process reads a file of mode 000 (root)");

            LoadResultRefusedException refused = Assert.Throws<LoadResultRefusedException>(() => LoadResultFile.ReadByPath(ResultPath));

            Assert.Equal(LoadOutcome.SandboxRuleId, refused.RuleId);
            Assert.StartsWith($"the result file {ResultPath} could not be read: ", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(ResultPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static bool CanOpen(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void AssertRefused(string path, string reason)
    {
        LoadResultRefusedException refused = Assert.Throws<LoadResultRefusedException>(() => LoadResultFile.ReadByPath(path));

        Assert.Equal(LoadOutcome.SandboxRuleId, refused.RuleId);
        Assert.Equal(reason, refused.Message);
    }
}
