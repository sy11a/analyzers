using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.FileTree;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #1426: the ownership rule of an outside-$HOME packages root and its chain (OwnedDirectoryChain). The judges are pinned on
/// stated facts, so an owner of another account or root needs no chown, and the read's guards turn a missing libc export or
/// another interop failure into a refusal, never a pass. The walk from "/" is pinned on real directories in
/// OwnedDirectoryChainWalkTests (large tier): in the small tier's user namespace "/" reads as the overflow uid, so a real
/// walk there is refused at "/" (as the fake ancestor of another account below is).
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class OwnedDirectoryChainTests : IDisposable
{
    private const uint Mode0700 = 0x1C0;
    private const uint Mode0755 = 0x1ED;
    private const uint Mode0770 = 0x1F8;
    private const uint Mode0777 = 0x1FF;
    private const uint Mode1770 = 0x3F8;
    private const uint Mode1777 = 0x3FF;
    private const uint Own = 1000;
    private const uint Stranger = 4242;
    private const uint PrivateGroup = 2000;
    private const uint ForeignGroup = 3000;
    private const string Check = "the packages root ownership check";

    private const UnixFileMode UserOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode EveryAccountCanWrite = UserOnly
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private readonly string _root = Path.Combine("/tmp", "sy11a-chain-" + Guid.NewGuid().ToString("N"));

    private static uint Me => UnixIdentity.EffectiveUserId();

    public void Dispose()
    {
        if (!Directory.Exists(_root))
        {
            return;
        }

        foreach (string directory in Directory.EnumerateDirectories(_root, "*", SearchOption.TopDirectoryOnly))
        {
            File.SetUnixFileMode(directory, UserOnly);
        }

        Directory.Delete(_root, recursive: true);
    }

    // ---- the directory itself, on stated facts ----

    [Fact]
    public void ADirectoryOfTheGatesAccountNobodyElseCanWrite_Passes()
        => Assert.Null(OwnedDirectoryChain.DirectoryRefusal((Own, ForeignGroup, Mode0700), Own, PrivateGroup));

    [Theory]
    [InlineData(Stranger)]
    [InlineData(0u)] // root's: the restore writes into it as the gate's account, so even root's is refused
    public void ADirectoryAnotherAccountOwns_IsRefusedNamingTheOwner(uint owner)
    {
        Assert.Equal(
            $"is owned by the account {owner}, not by the gate's user ({Own})",
            OwnedDirectoryChain.DirectoryRefusal((owner, owner, Mode0700), Own, PrivateGroup));
    }

    [Fact]
    public void ADirectoryEveryAccountCanWrite_IsRefused()
        => Assert.Equal("is writable by every account", OwnedDirectoryChain.DirectoryRefusal((Own, PrivateGroup, Mode0777), Own, PrivateGroup));

    [Fact]
    public void AGroupWritableDirectory_PassesOnlyForTheUsersPrivateGroup()
    {
        Assert.Null(OwnedDirectoryChain.DirectoryRefusal((Own, PrivateGroup, Mode0770), Own, PrivateGroup));
        Assert.Equal(
            "is writable by its group, and the group is not the gate user's own private group",
            OwnedDirectoryChain.DirectoryRefusal((Own, ForeignGroup, Mode0770), Own, PrivateGroup));
    }

    // A user without a private group: every group-writable directory is refused, whatever its group.
    [Fact]
    public void AGroupWritableDirectoryOfAUserWithoutAPrivateGroup_IsRefused()
        => Assert.NotNull(OwnedDirectoryChain.DirectoryRefusal((Own, PrivateGroup, Mode0770), Own, privateGroup: null));

    [Fact]
    public void ADirectoryTheStatCannotAnswerFor_IsRefused()
        => Assert.Contains("cannot be read for its owner and mode", OwnedDirectoryChain.DirectoryRefusal(facts: null, Own, PrivateGroup), StringComparison.Ordinal);

    // ---- an ancestor, on stated facts ----

    [Theory]
    [InlineData(0u, ForeignGroup, Mode0755)] // root's, closed
    [InlineData(0u, 0u, Mode1777)] // /tmp, /var/tmp
    [InlineData(Own, ForeignGroup, Mode0700)]
    [InlineData(Own, ForeignGroup, Mode1777)] // the user's own sticky directory
    [InlineData(Own, ForeignGroup, Mode1770)] // group-writable, sticky
    [InlineData(Own, PrivateGroup, Mode0770)] // group-writable for the private group only
    public void AnAncestorOfTheGatesAccountOrRootNobodyElseCanReplaceEntriesIn_Passes(uint uid, uint gid, uint mode)
        => Assert.Null(OwnedDirectoryChain.AncestorRefusal((uid, gid, mode), Own, PrivateGroup));

    [Theory]
    [InlineData(0u, 0u, Mode0777)]
    [InlineData(Own, ForeignGroup, Mode0777)]
    [InlineData(Own, ForeignGroup, Mode0770)] // a foreign group can write, no sticky bit
    public void AnAncestorOthersCanWriteWithoutTheStickyBit_IsRefused(uint uid, uint gid, uint mode)
    {
        Assert.Equal(
            "is writable by other accounts and has no sticky bit, so they can rename or replace the entries in it",
            OwnedDirectoryChain.AncestorRefusal((uid, gid, mode), Own, PrivateGroup));
    }

    [Theory]
    [InlineData(Mode0755)]
    [InlineData(Mode1777)]
    public void AnAncestorAnotherAccountOwns_IsRefusedWhateverItsMode(uint mode)
    {
        Assert.Equal(
            $"is owned by the account {Stranger}, neither the gate's user ({Own}) nor root",
            OwnedDirectoryChain.AncestorRefusal((Stranger, Stranger, mode), Own, PrivateGroup));
    }

    [Fact]
    public void AnAncestorTheStatCannotAnswerFor_IsRefused()
        => Assert.Contains("cannot be read for its owner and mode", OwnedDirectoryChain.AncestorRefusal(facts: null, Own, PrivateGroup), StringComparison.Ordinal);

    // ---- the read's guards (TmpEntryOwnership.Guarded, shared with the chain) ----

    [Fact]
    public void AVerdictOfAHostThatCanRead_IsTheVerdict()
    {
        RequireReadableHost();

        Assert.Equal("the verdict", TmpEntryOwnership.Guarded(Check, () => "the verdict"));
        Assert.Null(TmpEntryOwnership.Guarded(Check, () => null));
    }

    [Fact]
    public void ALibcWithoutTheExport_IsTheMissingExportRefusal()
    {
        RequireReadableHost();

        Assert.Equal(UnixStat.MissingExportLimitation(Check), TmpEntryOwnership.Guarded(Check, () => throw new DllNotFoundException("libc")));
        Assert.Equal(UnixStat.MissingExportLimitation(Check), TmpEntryOwnership.Guarded(Check, () => throw new EntryPointNotFoundException("fstat")));
    }

    // #1426: an interop failure inside the verdict (the private-group lookup of the judge included) is a refusal naming the
    // failure's type, not an exception out of the check.
    [Fact]
    public void AnInteropFailureOfTheRead_IsARefusalNamingItsType()
    {
        RequireReadableHost();

        Assert.Equal(
            $"{Check} reads Linux's libc stat, and the read failed with MarshalDirectiveException",
            TmpEntryOwnership.Guarded(Check, () => throw new System.Runtime.InteropServices.MarshalDirectiveException("bad layout")));
    }

    // Fail closed wherever the walk runs: a directory that is not there is never a pass (on the host the walk cannot open
    // it; in the small tier's user namespace it is refused at "/", which reads as the overflow uid).
    [Fact]
    public void AMissingDirectory_IsNeverAPass()
    {
        RequireLinux();
        string missing = Path.Combine(Fixture("present"), "missing");

        Assert.NotNull(OwnedDirectoryChain.Refusal(missing));
        Assert.False(Directory.Exists(missing), "the check made the directory it judged");
    }

    // The report of an entry another rule refused: " (owner N, mode M)" read through lstat, or empty when nothing is there.
    [Fact]
    public void OwnerAndMode_NamesTheEntrysOwnerAndModeOrNothing()
    {
        RequireLinux();
        string entry = Fixture("entry");
        File.SetUnixFileMode(entry, EveryAccountCanWrite);

        Assert.Equal($" (owner {Me}, mode 777)", OwnedDirectoryChain.OwnerAndMode(entry));
        Assert.Equal(string.Empty, OwnedDirectoryChain.OwnerAndMode(Path.Combine(_root, "absent")));
    }

    // A user-only directory of the fixture: <root>/<name>, the fixture root itself user-only below /tmp.
    private string Fixture(string name)
    {
        _ = Directory.CreateDirectory(_root, UserOnly);
        return Directory.CreateDirectory(Path.Combine(_root, name), UserOnly).FullName;
    }

    private static void RequireReadableHost()
    {
        string? limitation = UnixStat.HostLimitation(Check);
        Assert.SkipWhen(limitation is not null, limitation ?? string.Empty);
    }

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the owner and mode read is Linux's libc lstat.");
}
