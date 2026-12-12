using System.Runtime.Versioning;
using System.Security.Cryptography;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1441: the pin kinds beside the directory pin. <see cref="SandboxRootPin.TakeAbsent"/> pins a name that must not exist: an
/// entry already there when the plan is made - a file, a directory, a dangling link - is a refusal naming the path, and a missing
/// name is pinned and passes the comparison while it stays missing. <see cref="SandboxRootPin.TakeFile(string, string, string)"/> pins a regular file
/// only (a directory or a missing path is refused), and <see cref="SandboxRootPin.Take"/> still refuses a regular file.
/// <see cref="SandboxRootPin.TakeUnlinked"/> reads its own name without following a link: a link to a directory is refused.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class SandboxRootPinKindTests : IDisposable
{
    private readonly string _root = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-pin-kind-").FullName);

    public void Dispose() => PlantedGit.RemoveQuietly(_root);

    [Theory]
    [InlineData("file")]
    [InlineData("directory")]
    [InlineData("dangling link")]
    public void TakeAbsent_OnAnExistingEntry_IsRefused(string kind)
    {
        string path = Path.Combine(_root, ".git");
        ToolPlanFixture.PlantEntry(path, kind, Path.Combine(_root, "elsewhere"));

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => SandboxRootPin.TakeAbsent(path, "the `.git`", "remove it"));

        Assert.Equal(
            $"the `.git` {path} exists (when the plan was made), where the plan needs it absent; sandboxed repository code may have planted it, and the gate's later reads would trust what it names; nothing of it is read; remove it (decision 0009, #1441)",
            refusal.Message);
    }

    [Fact]
    public void TakeAbsent_OnAMissingName_PinsItsAbsence()
    {
        string path = Path.Combine(_root, "HEAD");

        SandboxRootPin pin = SandboxRootPin.TakeAbsent(path, "the HEAD", "remove it");

        Assert.True(pin.Absent);
        Assert.Equal(path, pin.Path);
        SandboxRootPin.RequireUnchanged([pin], SandboxRootPin.AfterExit);
    }

    [Theory]
    [InlineData("directory")]
    [InlineData("missing")]
    public void TakeFile_OnAnythingButARegularFile_IsRefused(string kind)
    {
        string path = Path.Combine(_root, ".git");
        if (kind is "directory")
        {
            _ = Directory.CreateDirectory(path);
        }

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => SandboxRootPin.TakeFile(path, "the pointer", "keep it"));

        Assert.Contains(path, refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TakeFile_PinsARegularFile_AndTakeStillRefusesOne()
    {
        string path = PlantPointer();

        SandboxRootPin pin = SandboxRootPin.TakeFile(path, "the pointer", "keep it");

        Assert.True(pin.File);
        SandboxRootPin.RequireUnchanged([pin], SandboxRootPin.AfterExit);
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => SandboxRootPin.Take(path, "the pointer", "keep it"));
        Assert.StartsWith($"the pointer {path} is not a directory the gate can pin", refusal.Message, StringComparison.Ordinal);
    }

    // M1: an unlinked pin reads its own name with lstat, so a link to a directory is not a directory it can pin; the followed
    // pin (Take) still pins what the link names.
    [Fact]
    public void TakeUnlinked_OnALinkToADirectory_IsRefused_AndTakeStillPinsIt()
    {
        string link = Link("link", Directory.CreateDirectory(Path.Combine(_root, "real")).FullName);

        AssertRefused(() => SandboxRootPin.TakeUnlinked(link, "the level", "keep it"), $"the level {link} is not a directory the gate can pin");

        SandboxRootPin pin = SandboxRootPin.Take(link, "the level", "keep it");
        Assert.Equal(link, pin.Path);
        SandboxRootPin.RequireUnchanged([pin], SandboxRootPin.AfterExit);
    }

    // M1: an unlinked pin records the directory at its name, not what a link there names: the directory renamed away and replaced
    // by a link to its new place fails the unlinked pin, while the followed pin (Take) of the same name still holds.
    [Fact]
    public void TakeUnlinked_OnADirectoryLaterReplacedByALinkToIt_FailsTheComparison_WhileTakeHolds()
    {
        string level = Directory.CreateDirectory(Path.Combine(_root, "level")).FullName;
        SandboxRootPin unlinked = SandboxRootPin.TakeUnlinked(level, "the level", "keep it");
        SandboxRootPin followed = SandboxRootPin.Take(level, "the level", "keep it");

        Directory.Move(level, level + "-moved");
        _ = Directory.CreateSymbolicLink(level, level + "-moved");

        Assert.True(unlinked.Unlinked);
        SandboxRootPin.RequireUnchanged([followed], SandboxRootPin.AfterExit);
        _ = AfterExitRefusal(unlinked, $"the level {level} is no longer the directory the plan pinned ({SandboxRootPin.AfterExit}); ");
    }

    // M1': a file pin reads its own name without following a link, so a link to a regular file is not a file it can pin.
    [Fact]
    public void TakeFile_OnALinkToARegularFile_IsRefused()
    {
        string target = Path.Combine(_root, "pointer-target");
        File.WriteAllText(target, "gitdir: /elsewhere\n");
        string link = Link(".git", target);

        AssertRefused(() => SandboxRootPin.TakeFile(link, "the pointer", "keep it"), $"the pointer {link} is not a regular file the gate can pin; ");
    }

    // A `.git` pointer file under the temp root; answers its path.
    private string PlantPointer()
    {
        string path = Path.Combine(_root, ".git");
        File.WriteAllText(path, "gitdir: /elsewhere\n");
        return path;
    }

    // A symbolic link named `name` under the temp root, to `target`.
    private string Link(string name, string target) => File.CreateSymbolicLink(Path.Combine(_root, name), target).FullName;

    // The comparison after the sandbox refuses `pin`, and the refusal starts with `expected`.
    private static BuildSandboxException AfterExitRefusal(SandboxRootPin pin, string expected)
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => SandboxRootPin.RequireUnchanged([pin], SandboxRootPin.AfterExit));
        Assert.StartsWith(expected, refusal.Message, StringComparison.Ordinal);
        return refusal;
    }

    // `take` is refused, and the refusal starts with `expected`.
    private static void AssertRefused(Func<SandboxRootPin> take, string expected)
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(take);
        Assert.StartsWith(expected, refusal.Message, StringComparison.Ordinal);
    }

    // M1': a file pin holds the file's content too, so a file it cannot read (mode 000) is refused at pin time.
    [Fact]
    public void TakeFile_OnAFileItCannotRead_IsRefused()
    {
        Assert.SkipWhen(RootUserAdvisory.EffectiveUserId() is 0, "root reads a file of mode 000");
        string path = PlantPointer();
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => SandboxRootPin.TakeFile(path, "the pointer", "keep it"));

            Assert.StartsWith($"the pointer {path} cannot be read to pin its content: ", refusal.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    // #1441: TakeFile with a caller's hash keeps that hash; the file rewritten in place afterwards fails the content comparison.
    [Fact]
    public void TakeFile_WithAHash_KeepsIt_AndARewrittenFileFailsTheComparison()
    {
        string path = PlantPointer();
        string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

        SandboxRootPin pin = SandboxRootPin.TakeFile(path, "the pointer", "keep it", hash);

        Assert.Equal(hash, pin.ContentSha256);
        SandboxRootPin.RequireUnchanged([pin], SandboxRootPin.BeforeStart);
        File.WriteAllText(path, "gitdir: /planted\n");
        _ = AfterExitRefusal(pin, $"the pointer {path} no longer holds what the plan read ({SandboxRootPin.AfterExit}); ");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void TakeFile_WithAnEmptyOrWhitespaceHash_Throws(string hash)
    {
        string path = PlantPointer();

        _ = Assert.Throws<ArgumentException>(() => SandboxRootPin.TakeFile(path, "the pointer", "keep it", hash));
    }

    // #1441: a file pin built by hand with the file's real identity but no content hash is refused, never compared as passing.
    [Fact]
    public void AFilePinWithNoContentHash_IsRefused()
    {
        string path = PlantPointer();
        (_, ulong device, ulong inode) = Assert.NotNull(UnixStat.TryLStatIdentity(path));
        SandboxRootPin pin = new(path, "the pointer", "keep it", device, inode, File: true, Unlinked: true);

        BuildSandboxException refusal = AfterExitRefusal(pin, $"the pointer {path} is pinned as a file with no content hash ({SandboxRootPin.AfterExit}); ");

        Assert.Contains("#1441", refusal.Message, StringComparison.Ordinal);
    }
}
