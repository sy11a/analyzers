using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1220 item 3: the check-to-bind argument of the tmpfs re-binds relies on a root-owned mount that carries the sticky bit
/// when other accounts can write to it. The mount's stat goes through a seam, so a row states the mount it wants; the rows
/// share the gate-seam collection because the seam is static.
/// </summary>
[Collection(GateSeamScope.CollectionName)]
public sealed class TmpMountOwnershipTests : IDisposable
{
    private const uint Directory1777 = 0x43FF;
    private const uint Directory0777 = 0x41FF;
    private const uint Directory0755 = 0x41ED;
    private const uint Own = 1000;
    private const uint Stranger = 4242;

    private readonly string _root = Path.Combine("/tmp", "sy11a-mount-" + Guid.NewGuid().ToString("N"));

    public TmpMountOwnershipTests() => _ = Directory.CreateDirectory(_root);

    public void Dispose()
    {
        TmpEntryOwnership.MountStatRead = null;
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData(0u, Directory1777)]
    [InlineData(0u, Directory0755)]
    [InlineData(Own, Directory1777)] // a sandbox's or a container's own /tmp
    [InlineData(Own, Directory0755)]
    public void ARootOrOwnStickyOrClosedMount_IsSound(uint uid, uint mode)
        => Assert.Null(TmpEntryOwnership.JudgeMount((uid, uid, mode), Own));

    [Fact]
    public void AMountWithoutTheStickyBitThatOthersCanWrite_IsRefused()
    {
        string? reason = TmpEntryOwnership.JudgeMount((0u, 0u, Directory0777), Own);

        Assert.NotNull(reason);
        Assert.Contains("no sticky bit", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AMountAnotherAccountOwns_IsRefused()
    {
        string? reason = TmpEntryOwnership.JudgeMount((Stranger, Stranger, Directory1777), Own);

        Assert.NotNull(reason);
        Assert.Contains("neither the gate's user", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AMountTheStatCannotAnswer_IsRefused()
        => Assert.NotNull(TmpEntryOwnership.JudgeMount(facts: null, Own));

    // Through the validator: a clean feed under a mount without the sticky bit is the SY-SANDBOX refusal naming the mount.
    [Fact]
    public void AFeedUnderANonStickyTmp_IsRefusedNamingTheMount()
    {
        RequireLinux();
        string feed = Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName;
        TmpEntryOwnership.MountStatRead = _ => (0u, 0u, Directory0777);

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.Validate([feed]));

        Assert.Contains("(the mount /tmp)", ex.Message, StringComparison.Ordinal);
        Assert.Contains("no sticky bit", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AToolCreatedPathUnderAMountTheStatCannotAnswer_IsRefused()
    {
        RequireLinux();
        string file = Path.Combine(_root, "inject.props");
        File.WriteAllText(file, "<Project />");
        TmpEntryOwnership.MountStatRead = _ => null;

        BuildSandboxException ex = Assert.Throws<BuildSandboxException>(() => SandboxBindValidator.ValidateToolCreated([file]));

        Assert.Contains("(the mount /tmp)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFeedUnderTheRealTmp_IsKept()
    {
        RequireLinux();
        string feed = Directory.CreateDirectory(Path.Combine(_root, "feed")).FullName;

        Assert.Equal([feed], SandboxBindValidator.Validate([feed]));
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The tmpfs mounts are Linux only.");
}
