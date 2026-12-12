using System.Runtime.InteropServices;
using Sy11a.Gate;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The private-group member rule (#1220 item 4): a group entry whose gr_mem names only the gate's own user
/// (<c>admin:x:1000:admin</c>) is still that user's private group; any other name makes it a shared group. The rows hand
/// the walk a native NULL-terminated name array, the shape the C library's group entry carries.
/// </summary>
public sealed class UnixIdentityMemberTests
{
    private const string Own = "admin";

    [Fact]
    public void AMemberListOfOnlyTheUsersOwnName_HasNoOtherMember() =>
        Assert.False(WithMembers([Own], members => UnixIdentity.HasMemberOtherThan(members, Own)));

    [Fact]
    public void TheUsersOwnGroupListingOnlyTheUser_IsThePrivateGroup()
    {
        bool hasOthers = WithMembers([Own], members => UnixIdentity.HasMemberOtherThan(members, Own));
        UnixIdentity.UserIdentity user = new(Uid: 1000, Name: Own, PrimaryGroupId: 1000);
        UnixIdentity.GroupIdentity group = new(Gid: 1000, Name: Own, HasMembers: hasOthers);

        Assert.True(UnixIdentity.IsPrivateGroup(user, group));
    }

    [Theory]
    [InlineData("bob")]
    [InlineData("Admin")]
    [InlineData("admin2")]
    public void AnotherName_IsAnotherMember(string other)
    {
        Assert.True(WithMembers([Own, other], members => UnixIdentity.HasMemberOtherThan(members, Own)));
        Assert.True(WithMembers([other, Own], members => UnixIdentity.HasMemberOtherThan(members, Own)));
    }

    [Fact]
    public void AnEmptyListOrNoList_HasNoOtherMember()
    {
        Assert.False(WithMembers([], members => UnixIdentity.HasMemberOtherThan(members, Own)));
        Assert.False(UnixIdentity.HasMemberOtherThan(nint.Zero, Own));
    }

    [Fact]
    public void AListLongerThanTheBound_CountsAsMembers()
    {
        string[] many = [.. Enumerable.Repeat(Own, 80)];

        Assert.True(WithMembers(many, members => UnixIdentity.HasMemberOtherThan(members, Own)));
    }

    // A native NULL-terminated array of UTF-8 names, freed after the read.
    private static bool WithMembers(string[] names, Func<nint, bool> read)
    {
        nint[] entries = new nint[names.Length];
        nint array = Marshal.AllocHGlobal((names.Length + 1) * nint.Size);
        try
        {
            for (int i = 0; i < names.Length; i++)
            {
                entries[i] = Marshal.StringToCoTaskMemUTF8(names[i]);
                Marshal.WriteIntPtr(array, i * nint.Size, entries[i]);
            }

            Marshal.WriteIntPtr(array, names.Length * nint.Size, nint.Zero);
            return read(array);
        }
        finally
        {
            foreach (nint entry in entries)
            {
                Marshal.FreeCoTaskMem(entry);
            }

            Marshal.FreeHGlobal(array);
        }
    }
}
