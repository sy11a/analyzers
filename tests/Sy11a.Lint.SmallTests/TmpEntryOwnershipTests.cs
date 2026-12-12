using System.Runtime.Versioning;
using Sy11a.Gate;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// #486-4 / #550-1: the ownership rule for a build input bound back from under a tmpfs mount. The rule on stated facts
/// (owner, group, mode), so the owner of another account needs no chown.
/// </summary>
public sealed class TmpEntryOwnershipTests
{
    private const uint Own = 1000;

    private static readonly Func<uint, bool> _noPrivateGroup = _ => false;

    private static readonly Func<uint, bool> _onlyGroup2000 = gid => gid is 2000;

    private const UnixFileMode EveryAccountCanWrite =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    [Theory]
    [InlineData(1000u, 0x1EDu)] // 0755, own
    [InlineData(0u, 0x1EDu)] // root's
    [InlineData(1000u, 0x180u)] // 0600
    public void OwnOrRootEntryNobodyElseCanWrite_IsSafe(uint uid, uint mode)
        => Assert.Null(TmpEntryOwnership.Judge((uid, 1000u, mode), Own, _noPrivateGroup));

    // Allowance 1 (the rule GateNuGetConfig shares): root's entry, even with a group the user is not in.
    [Fact]
    public void RootOwnedEntry_IsAllowed()
        => Assert.Null(TmpEntryOwnership.Judge((0u, 0u, 0x1EDu), Own, _noPrivateGroup));

    // Allowance 2: the group-write bit of the user's own private group (umask 002).
    [Fact]
    public void GroupWritableEntryOfThePrivateGroup_IsAllowed()
        => Assert.Null(TmpEntryOwnership.Judge((Own, 2000u, 0x1FDu), Own, _onlyGroup2000));

    [Fact]
    public void EntryOfAnotherAccount_IsRefusedWhateverItsMode()
    {
        string? reason = TmpEntryOwnership.Judge((1001u, 1001u, 0x180u), Own, _noPrivateGroup);

        Assert.NotNull(reason);
        Assert.Contains("owned by the account 1001", reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x1EEu)] // 0756
    [InlineData(0x1FFu)] // 0777
    [InlineData(0x3FFu)] // 1777 sticky, still every account
    public void EntryEveryAccountCanWrite_IsRefused(uint mode)
        => Assert.Equal("is writable by every account", TmpEntryOwnership.Judge((Own, 1000u, mode), Own, _noPrivateGroup));

    [Fact]
    public void GroupWritableEntry_IsRefusedUnlessTheGroupIsTheUsersPrivateGroup()
    {
        Assert.Contains("writable by its group", TmpEntryOwnership.Judge((Own, 3000u, 0x1F5u), Own, _onlyGroup2000), StringComparison.Ordinal);
        Assert.Null(TmpEntryOwnership.Judge((Own, 2000u, 0x1F5u), Own, _onlyGroup2000));
    }

    [Fact]
    public void EntryTheStatCannotAnswerFor_IsRefused()
        => Assert.Contains("cannot be read", TmpEntryOwnership.Judge(facts: null, Own, _noPrivateGroup), StringComparison.Ordinal);

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void RealOwnEntryOfTheCurrentUser_IsSafeAndAWorldWritableOneIsNot()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The stat read is Linux's libc.");
        string directory = Directory.CreateTempSubdirectory("sy11a-ownership-").FullName;
        try
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Assert.Null(TmpEntryOwnership.Refusal(directory));

            File.SetUnixFileMode(directory, EveryAccountCanWrite);
            Assert.Equal("is writable by every account", TmpEntryOwnership.Refusal(directory));
        }
        finally
        {
            Directory.Delete(directory);
        }
    }
}
