using System.Runtime.Versioning;
using System.Text.Json;
using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The files of one load run (#1369 S2b): the load child writes each result into a new file only (<see cref="LoadResultWriter"/>),
/// in the same source-generated contract the parent reads with; and the run directory is removed with everything in it once the
/// step is done, a directory that is already gone being no failure (<see cref="ToolRunDirectories"/>).
/// </summary>
public sealed class LoadRunFilesTests : IDisposable
{
    private const string Nonce = "00112233445566778899AABBCCDDEEFF";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void AFailedResult_IsWrittenInTheContractTheParentReads()
    {
        string path = _temp.Combine("load-result-0.json");

        LoadResultWriter.Write(LoadResultWriter.Failed(Nonce, new LoadOutcome.Failed("no SDK", LoadOutcome.SandboxRuleId)), path);

        LoadResult read = JsonSerializer.Deserialize(File.ReadAllBytes(path), LoadResultJsonContext.Default.LoadResult)!;
        Assert.Equal(LoadResult.CurrentSchema, read.Schema);
        Assert.Equal(Nonce, read.Nonce);
        Assert.Equal(LoadResultStatus.Failed, read.Status);
        Assert.Equal(new LoadResultFailure("no SDK", LoadOutcome.SandboxRuleId), read.Failure);
        Assert.Empty(read.Paths);
        Assert.Empty(read.Diagnostics);
        Assert.Empty(read.Projects);
        Assert.Empty(read.EvaluatedOutsideLoad);
    }

    // A file planted at the result path before the child writes is never overwritten: the write fails, and the parent finds the
    // planted file under the child's exit (which the reader refuses).
    [Fact]
    public void AResultFileAlreadyThere_IsNeverOverwritten()
    {
        string path = _temp.WriteFile("load-result-0.json", "planted");

        _ = Assert.Throws<IOException>(() => LoadResultWriter.Write(LoadResultWriter.Failed(Nonce, new LoadOutcome.Failed("x")), path));

        Assert.Equal("planted", File.ReadAllText(path));
    }

    [Fact]
    public void ARunDirectory_IsRemovedWithEverythingInIt()
    {
        DirectoryInfo run = Directory.CreateDirectory(_temp.Combine("sy11a-arch-load-1"));
        _ = _temp.WriteFile("sy11a-arch-load-1/load-request.json", "{}");
        _ = _temp.WriteFile("sy11a-arch-load-1/home/.nuget/NuGet/NuGet.Config", "<configuration />");

        ToolRunDirectories.Delete(run);

        Assert.False(Directory.Exists(run.FullName));
    }

    // A directory the process may not empty (a read-only folder inside) is left to the temp folder's own cleanup: no failure.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void ARunDirectoryThatCannotBeRemoved_IsLeftWithNoFailure()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the row makes a folder read-only with Unix modes");
        DirectoryInfo run = Directory.CreateDirectory(_temp.Combine("sy11a-arch-load-2"));
        string locked = Directory.CreateDirectory(_temp.Combine("sy11a-arch-load-2", "locked")).FullName;
        _ = _temp.WriteFile("sy11a-arch-load-2/locked/result.json", "{}");
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            ToolRunDirectories.Delete(run);

            Assert.True(File.Exists(Path.Combine(locked, "result.json")));
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void ARunDirectoryThatIsAlreadyGone_IsNoFailure()
    {
        DirectoryInfo run = new(_temp.Combine("sy11a-arch-load-gone"));

        ToolRunDirectories.Delete(run);

        Assert.False(Directory.Exists(run.FullName));
    }
}
