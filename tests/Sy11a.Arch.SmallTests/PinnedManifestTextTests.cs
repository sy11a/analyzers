using System.Runtime.Versioning;
using System.Text;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The manifest bytes the gate judges are the ones read before the sandboxed load (#1419): profile mode's
/// <see cref="ProfileManifestText"/> holds the workspace manifest as read before the load, and repository mode's
/// <see cref="ManifestReader.Read(string, PinnedManifest)"/> parses what the repository pin read, not the file on disk. The
/// read is <see cref="PinnedManifest"/>'s one link-safe, bounded read: a link, a second hard name, a FIFO or a file past
/// 16 MiB is an SY-MANIFEST problem and never opened or followed; a byte order mark decodes as File.ReadAllText decodes
/// it; the fingerprint is of the bytes that were decoded. A manifest that is missing keeps the SY-MANIFEST message of the
/// read it replaced. Linux only: the read walks descriptors through libc there.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class PinnedManifestTextTests : IDisposable
{
    private const string Original = "version: 1\nlayers:\n  App:\n    namespaces: [\"App\"]\nrules:\n  - from: App\n    to: [\"@dotnet-core\"]\n    principle: original\n";

    private const string Weakened = "version: 1\nlayers:\n  App:\n    namespaces: [\"App\"]\nrules:\n  - from: App\n    to: [\"@dotnet-core\", \"N:Core\"]\n    principle: weakened\n";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static void SkipUnlessLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the manifest read walks descriptors through Linux's libc");

    private static string PrincipleOf(ManifestLoad load) => Assert.Single(load.Manifest.Rules).Principle;

    // Puts something that is not one regular file at `path` - `kind` names it - and answers the words the read refuses it
    // with. The link and the hard link lead to a valid manifest, so a read that followed them would parse it.
    private string Plant(string kind, string path)
    {
        switch (kind)
        {
            case "symbolic link":
                {
                    TestLinks.FileLink(path, _temp.WriteFile("ws/policy.yaml", Original));
                    return path + " is a symbolic link, and the read does not follow it";
                }

            case "hard link":
                {
                    SpecialFiles.HardLink(_temp.WriteFile("ws/policy.yaml", Original), path);
                    return "it has more than one hard link";
                }

            case "FIFO":
                {
                    SpecialFiles.Fifo(path);
                    return "it is a FIFO, not a regular file";
                }

            default:
                {
                    WriteSparse(path, PinnedManifest.MaxBytes + 1);
                    return "it is past the 16777216-byte bound of the read";
                }
        }
    }

    // A file of `length` bytes that holds no data blocks (a hole), so the bound row writes nothing.
    private static void WriteSparse(string path, long length)
    {
        using FileStream sparse = new(path, FileMode.CreateNew, FileAccess.Write);
        sparse.SetLength(length);
    }

    // Row 1 (1f3926848, unit form): the workspace manifest rewritten after the read is not what Parse judges.
    [Fact]
    public void ProfileManifestText_ParsesTheBytesReadBeforeTheFileChanged()
    {
        SkipUnlessLinux();
        string path = _temp.WriteFile("ws/architecture.yaml", Original);
        ProfileManifestText text = ProfileManifestText.Read(path);

        File.WriteAllText(path, Weakened);

        Assert.Equal(Original, text.Text);
        Assert.Null(text.MissingMessage);
        Assert.Equal("original", PrincipleOf(text.Parse()));
    }

    // Row 2: a workspace without a manifest (its directory there or not) keeps the SY-MANIFEST message
    // ManifestReader.ReadFile gives, thrown by Parse (after the load), not by Read (before it).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ProfileManifestText_AMissingManifestKeepsTheOldMessageForParse(bool directoryExists)
    {
        SkipUnlessLinux();
        string path = _temp.Combine("ws", "architecture.yaml");
        if (directoryExists)
        {
            _ = Directory.CreateDirectory(_temp.Combine("ws"));
        }

        ManifestMissingException expected = Assert.Throws<ManifestMissingException>(() => ManifestReader.ReadFile(path));

        ProfileManifestText text = ProfileManifestText.Read(path);

        Assert.Null(text.Text);
        Assert.Equal(expected.Message, text.MissingMessage);
        ManifestMissingException thrown = Assert.Throws<ManifestMissingException>(() => text.Parse());
        Assert.Equal(expected.Message, thrown.Message);
    }

    // Row 3 (4557f3195, review minor 2): repository mode parses the manifest the pin read whatever the disk holds now -
    // another manifest, or none. The pin is required: a null pin throws instead of falling back to the disk, which only the
    // pin-less Read(root) reads.
    [Fact]
    public void ManifestReader_ParsesThePinnedManifestAndIgnoresTheDisk()
    {
        SkipUnlessLinux();
        string path = _temp.WriteFile("architecture.yaml", Original);
        PinnedManifest pinned = PinnedManifest.Read(path, _temp.Path);
        File.WriteAllText(path, Weakened);

        Assert.Equal("original", PrincipleOf(ManifestReader.Read(_temp.Path, pinned)));
        Assert.Equal("weakened", PrincipleOf(ManifestReader.Read(_temp.Path)));
        _ = Assert.Throws<ArgumentNullException>(() => ManifestReader.Read(_temp.Path, pinned: null!));
        File.Delete(path);
        Assert.Equal("original", PrincipleOf(ManifestReader.Read(_temp.Path, pinned)));
    }

    // Row 4 (4557f3195, stricter): a workspace manifest that is not one regular file within the bound is SY-MANIFEST with
    // the read's own words, its target never judged. On 7451c79c7 File.ReadAllText followed the link and the second name
    // (the policy's text), read the 16 MiB of NULs, and blocked on the FIFO.
    [Theory]
    [InlineData("symbolic link")]
    [InlineData("hard link")]
    [InlineData("FIFO")]
    [InlineData("past the bound")]
    public void ProfileManifestText_AManifestThatIsNotOneRegularFile_IsSyManifest(string kind)
    {
        SkipUnlessLinux();
        string path = _temp.Combine("ws", "architecture.yaml");
        _ = Directory.CreateDirectory(_temp.Combine("ws"));
        string reason = Plant(kind, path);

        ProfileManifestText text = ProfileManifestText.Read(path);

        ManifestReadRefusal.AssertRefused<ManifestMissingException>(text.Text, text.MissingMessage, () => text.Parse(), path, reason);
    }

    // Row 5 (4557f3195, not a vacuity row: File.ReadAllText decoded the same way): the one capped read decodes a byte order
    // mark as File.ReadAllText does (UTF-8 and UTF-16 marks dropped, no mark read as UTF-8), and the fingerprint the pin
    // keeps is of the bytes the text came from, the one PinnedFileFingerprint.Of gives the file.
    [Theory]
    [InlineData("utf-8 mark")]
    [InlineData("utf-16 mark")]
    [InlineData("no mark")]
    public void PinnedManifest_DecodesAByteOrderMarkAsFileReadAllText(string mark)
    {
        SkipUnlessLinux();
        Encoding encoding = mark is "utf-16 mark" ? Encoding.Unicode : new UTF8Encoding(encoderShouldEmitUTF8Identifier: mark is "utf-8 mark");
        string path = _temp.Combine("architecture.yaml");
        File.WriteAllBytes(path, [.. encoding.GetPreamble(), .. encoding.GetBytes(Original)]);

        PinnedManifest read = PinnedManifest.Read(path, _temp.Path);

        Assert.Equal(Original, read.Text);
        Assert.Equal(File.ReadAllText(path), read.Text);
        Assert.Null(read.Problem);
        Assert.Equal(PinnedFileFingerprint.Of(path), read.Fingerprint, StringComparer.Ordinal);
        Assert.Equal("original", PrincipleOf(read.Parse(path)));
    }
}
