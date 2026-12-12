using System.Runtime.Versioning;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// <see cref="PinnedFileFingerprint"/> (#1419): one file's fingerprint in the repository pin - the link's own target, then the
/// SHA-256 of a regular file's bytes, the kind of anything else, or "gone". A FIFO is named by its kind and never opened (an
/// open with no writer would block, so a row that returns proves it). Linux only: the kind is read through libc's stat there.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class PinnedFileFingerprintTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static void SkipUnlessLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the pin reads the kind through Linux's libc stat");

    [Fact]
    public void IdenticalBytes_GiveAnEqualFingerprint()
    {
        SkipUnlessLinux();
        string first = _temp.WriteFile("a.txt", "same bytes\n");
        string second = _temp.WriteFile("b.txt", "same bytes\n");

        string fingerprint = PinnedFileFingerprint.Of(first);

        Assert.Equal(fingerprint, PinnedFileFingerprint.Of(second), StringComparer.Ordinal);
        Assert.StartsWith("\nsha256 ", fingerprint, StringComparison.Ordinal);
    }

    [Fact]
    public void OneChangedByte_GivesADifferentFingerprint()
    {
        SkipUnlessLinux();
        string path = _temp.WriteFile("a.txt", "same bytes\n");
        string before = PinnedFileFingerprint.Of(path);

        File.WriteAllText(path, "same bytez\n");

        Assert.NotEqual(before, PinnedFileFingerprint.Of(path), StringComparer.Ordinal);
    }

    [Fact]
    public void AMissingPath_IsGone()
    {
        SkipUnlessLinux();

        Assert.Equal("\ngone", PinnedFileFingerprint.Of(_temp.Combine("missing.txt")), StringComparer.Ordinal);
    }

    [Fact]
    public void ADirectory_IsADirectory()
    {
        SkipUnlessLinux();
        string directory = Directory.CreateDirectory(_temp.Combine("folder")).FullName;

        Assert.Equal("\na directory", PinnedFileFingerprint.Of(directory), StringComparer.Ordinal);
    }

    // The FIFO has no writer: an open for reading would block this call for good, so its return is the proof that the
    // fingerprint stat'ed it and never opened it.
    [Fact]
    public void AFifo_IsAFifoAndIsNeverOpened()
    {
        SkipUnlessLinux();
        string fifo = _temp.Combine("pipe");
        SpecialFiles.Fifo(fifo);

        Assert.Equal("\na FIFO", PinnedFileFingerprint.Of(fifo), StringComparer.Ordinal);
    }

    // A link retargeted to a file with the same bytes: the followed half is equal, the link's own target is not.
    [Fact]
    public void ARetargetedLink_ChangesTheFingerprintEvenOverIdenticalBytes()
    {
        SkipUnlessLinux();
        string first = _temp.WriteFile("a.txt", "same bytes\n");
        string second = _temp.WriteFile("b.txt", "same bytes\n");
        string link = _temp.Combine("link.txt");
        TestLinks.FileLink(link, first);
        string before = PinnedFileFingerprint.Of(link);

        File.Delete(link);
        TestLinks.FileLink(link, second);
        string after = PinnedFileFingerprint.Of(link);

        Assert.Equal(first + "\n" + PinnedFileFingerprint.Of(first)[1..], before, StringComparer.Ordinal);
        Assert.Equal(second + "\n" + PinnedFileFingerprint.Of(second)[1..], after, StringComparer.Ordinal);
        Assert.NotEqual(before, after, StringComparer.Ordinal);
    }

    // ---- the fingerprint of bytes the caller read (4557f3195) ----

    // PinnedManifest hashes the bytes it decoded: for a regular file with no link that is the answer Of reads from the
    // file itself, empty and non-ASCII bytes included, so the pin compares it with a later Of.
    [Theory]
    [InlineData("")]
    [InlineData("version: 1\n")]
    [InlineData("\uFEFFprinciple: caf\u00E9\n")]
    public void OfRegularBytes_IsWhatOfGivesTheSameFile(string content)
    {
        SkipUnlessLinux();
        string path = _temp.WriteFile("manifest.yaml", content);

        Assert.Equal(PinnedFileFingerprint.Of(path), PinnedFileFingerprint.OfRegularBytes(File.ReadAllBytes(path)), StringComparer.Ordinal);
    }

    // ---- what a pin-time fingerprint pins (7451c79c7, review minor 5) ----

    // An unreadable answer (the bytes, or the link itself) and a link-less "gone" pin nothing; a dangling link (its
    // target is part of the fingerprint) and a regular file do.
    [Theory]
    [InlineData("\nunreadable: UnauthorizedAccessException", false, false, false)]
    [InlineData("unreadable link: IOException", false, false, false)]
    [InlineData("\ngone", false, true, false)]
    [InlineData("missing.txt\ngone", true, false, false)]
    [InlineData("\nsha256 00FF", true, false, true)]
    [InlineData("\na directory", true, false, false)]
    [InlineData("\na FIFO", true, false, false)]
    public void Pins_IsGoneAndIsRegularFile_ReadTheFingerprint(string fingerprint, bool pins, bool gone, bool regular)
    {
        Assert.Equal(pins, PinnedFileFingerprint.Pins(fingerprint));
        Assert.Equal(gone, PinnedFileFingerprint.IsGone(fingerprint));
        Assert.Equal(regular, PinnedFileFingerprint.IsRegularFile(fingerprint));
    }

    // A link target may hold a newline or start with "unreadable": the followed part after the last separator decides,
    // so neither is a false refusal. Real links over a real file.
    [Theory]
    [InlineData("odd\nname.txt")]
    [InlineData("unreadable.txt")]
    public void ALinkTargetThatLooksLikeAnAnswer_StillPins(string targetName)
    {
        SkipUnlessLinux();
        _ = _temp.WriteFile(targetName, "bytes\n");
        string link = _temp.Combine("link");
        TestLinks.FileLink(link, targetName);

        string fingerprint = PinnedFileFingerprint.Of(link);

        Assert.StartsWith(targetName + "\n", fingerprint, StringComparison.Ordinal);
        Assert.True(PinnedFileFingerprint.Pins(fingerprint), fingerprint);
        Assert.True(PinnedFileFingerprint.IsRegularFile(fingerprint), fingerprint);
        Assert.False(PinnedFileFingerprint.IsGone(fingerprint), fingerprint);
    }

    // ---- a followed stat that fails (bf08b72d0, review minor 4) ----

    // A link that loops on itself: the followed stat answers ELOOP, which for a link is the pinned kind "unfollowable"
    // after the link's own target. On bf08b72d0 it was "unreadable stat: errno 40" and refused the pin.
    [Fact]
    public void ASelfLoopLink_IsUnfollowableAndPins()
    {
        SkipUnlessLinux();
        string loop = _temp.Combine("loop");
        TestLinks.FileLink(loop, "loop");

        string fingerprint = PinnedFileFingerprint.Of(loop);

        Assert.Equal("loop\nunfollowable: errno 40", fingerprint, StringComparer.Ordinal);
        Assert.True(PinnedFileFingerprint.Pins(fingerprint), fingerprint);
    }

    // A plain file (no link) under a directory with mode 000: the stat answers EACCES, which is no absence and, with no
    // link to record, pins nothing.
    [Fact]
    public void AFileUnderAnUnsearchableDirectory_IsUnreadableAndDoesNotPin()
    {
        SkipUnlessLinux();
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "a privileged user searches a mode-000 directory all the same");
        string file = _temp.WriteFile("locked/f.txt", "f\n");
        string directory = _temp.Combine("locked");
        File.SetUnixFileMode(directory, UnixFileMode.None);
        string fingerprint;
        try
        {
            fingerprint = PinnedFileFingerprint.Of(file);
        }
        finally
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.Equal("\nunreadable stat: errno 13", fingerprint, StringComparer.Ordinal);
        Assert.False(PinnedFileFingerprint.Pins(fingerprint), fingerprint);
    }
}
