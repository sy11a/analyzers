using System.Runtime.Versioning;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The per-run copy of the gate's targets files (#459): Create copies and hashes them into &lt;tempRoot&gt;/tool and marks
/// them read-only; Verify reports a copy that changed or went missing during the build.
/// </summary>
public sealed class RunTargetsCopyTests : IDisposable
{
    private const string TargetsFileName = "sy11a-lint.targets";
    private const string InjectTargetsFileName = "sy11a.inject.targets";
    private const string TargetsText = "<Project><Target Name=\"Sy11aLint\" /></Project>\n";
    private const string InjectTargetsText = "<Project><Target Name=\"Sy11aInject\" /></Project>\n";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-run-targets-").FullName;

    private string Source => Path.Combine(_root, "source");

    private string TempRoot => Path.Combine(_root, "run");

    public void Dispose()
    {
        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            MakeWritable(file);
        }

        foreach (string directory in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories))
        {
            MakeTraversable(directory);
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void UnchangedCopies_VerifyIsNullAndTheTargetsCopyHasTheSourceBytes()
    {
        WriteSource(withInject: true);

        RunTargetsCopy copy = RunTargetsCopy.Create(Source, TempRoot);

        Assert.Equal(Path.Combine(TempRoot, "tool", TargetsFileName), copy.TargetsPath);
        Assert.Equal(File.ReadAllBytes(Path.Combine(Source, TargetsFileName)), File.ReadAllBytes(copy.TargetsPath));
        Assert.Equal(
            File.ReadAllBytes(Path.Combine(Source, InjectTargetsFileName)),
            File.ReadAllBytes(Path.Combine(TempRoot, "tool", InjectTargetsFileName)));
        Assert.Null(copy.Verify());
    }

    [Theory]
    [InlineData(TargetsFileName)]
    [InlineData(InjectTargetsFileName)]
    public void ACopyChangedAfterCreate_VerifySaysItChangedDuringTheBuild(string fileName)
    {
        (RunTargetsCopy copy, string copyPath) = CreateCopyAndMakeWritable(fileName);

        File.WriteAllText(copyPath, "<Project><Target Name=\"Tampered\" /></Project>\n");

        string? message = copy.Verify();

        Assert.NotNull(message);
        Assert.Contains("changed during the build", message, StringComparison.Ordinal);
        Assert.Contains(fileName, message, StringComparison.Ordinal);
        Assert.Contains(copyPath, message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TargetsFileName)]
    [InlineData(InjectTargetsFileName)]
    public void ACopyDeletedAfterCreate_VerifySaysItIsMissingAfterTheBuild(string fileName)
    {
        (RunTargetsCopy copy, string copyPath) = CreateCopyAndMakeWritable(fileName);

        File.Delete(copyPath);

        string? message = copy.Verify();

        Assert.NotNull(message);
        Assert.Contains("is missing after the build", message, StringComparison.Ordinal);
        Assert.Contains(fileName, message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutInjectTargetsInTheSource_OnlyTheLintTargetsIsCopiedAndVerifyIsNull()
    {
        WriteSource(withInject: false);

        RunTargetsCopy copy = RunTargetsCopy.Create(Source, TempRoot);

        string copied = Assert.Single(Directory.GetFiles(Path.Combine(TempRoot, "tool")));
        Assert.Equal(copy.TargetsPath, copied);
        Assert.Null(copy.Verify());
    }

    [Fact]
    [SupportedOSPlatform("linux")]
    public void OnUnix_TheCopiesAreReadOnlyForEveryone()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes");
        WriteSource(withInject: true);
        const UnixFileMode SourceMode =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        File.SetUnixFileMode(Path.Combine(Source, TargetsFileName), SourceMode);
        File.SetUnixFileMode(Path.Combine(Source, InjectTargetsFileName), SourceMode);

        RunTargetsCopy copy = RunTargetsCopy.Create(Source, TempRoot);

        const UnixFileMode ReadOnly = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        Assert.Equal(ReadOnly, File.GetUnixFileMode(copy.TargetsPath));
        Assert.Equal(ReadOnly, File.GetUnixFileMode(Path.Combine(TempRoot, "tool", InjectTargetsFileName)));
    }

    [Fact]
    public void DeleteRunRoot_RemovesARootWhoseToolFolderHoldsTheReadOnlyCopies()
    {
        WriteSource(withInject: true);
        _ = RunTargetsCopy.Create(Source, TempRoot);

        RunTargetsCopy.DeleteRunRoot(TempRoot);

        Assert.False(Directory.Exists(TempRoot));
    }

    [Fact]
    public void DeleteRunRoot_RemovesARootWithoutAToolFolder()
    {
        _ = Directory.CreateDirectory(TempRoot);
        File.WriteAllText(Path.Combine(TempRoot, "build.log"), "log\n");

        RunTargetsCopy.DeleteRunRoot(TempRoot);

        Assert.False(Directory.Exists(TempRoot));
    }

    [Fact]
    public void DeleteRunRoot_OnAMissingRoot_DoesNotThrow()
    {
        Exception? thrown = Record.Exception(() => RunTargetsCopy.DeleteRunRoot(TempRoot));

        Assert.Null(thrown);
        Assert.False(Directory.Exists(TempRoot));
    }

    // #962, the Opus final round: the reset walks the WHOLE run root, not only the tool copies - the sandboxed restore
    // and the build write more than those - and a directory they left without the user write bit (0555 refuses the
    // deletion of its own contents: removing an entry needs write permission on the PARENT) leaked the whole root in
    // TMPDIR. The reset gives the user bits back, so the root goes.
    [Fact]
    [SupportedOSPlatform("linux")]
    public void DeleteRunRoot_RemovesARootWithADirectoryThatLostItsWriteBit()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes");
        _ = Directory.CreateDirectory(TempRoot);
        string locked = Directory.CreateDirectory(Path.Combine(TempRoot, "restore-home", ".nuget")).FullName;
        File.WriteAllText(Path.Combine(locked, "package.txt"), "state");
        File.SetUnixFileMode(
            locked,
            UnixFileMode.UserRead | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        RunTargetsCopy.DeleteRunRoot(TempRoot);

        Assert.False(Directory.Exists(TempRoot));
    }

    private (RunTargetsCopy Copy, string CopyPath) CreateCopyAndMakeWritable(string fileName)
    {
        WriteSource(withInject: true);
        RunTargetsCopy copy = RunTargetsCopy.Create(Source, TempRoot);
        string copyPath = Path.Combine(TempRoot, "tool", fileName);
        MakeWritable(copyPath);
        return (copy, copyPath);
    }

    private void WriteSource(bool withInject)
    {
        _ = Directory.CreateDirectory(Source);
        File.WriteAllText(Path.Combine(Source, TargetsFileName), TargetsText);
        if (!withInject)
        {
            return;
        }

        File.WriteAllText(Path.Combine(Source, InjectTargetsFileName), InjectTargetsText);
    }

    private static void MakeWritable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    // The user bits of a directory, the search bit included: a row that leaves a directory without its write bit behind
    // (the run root's own reset is about exactly that) must not fail the cleanup.
    private static void MakeTraversable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
