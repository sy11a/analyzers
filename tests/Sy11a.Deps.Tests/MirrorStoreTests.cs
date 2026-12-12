using System.Runtime.Versioning;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Tests;

/// <summary>
/// The store's cleanup (0011 R-020): a failed download takes back its own temp file and nothing else. And the store's trust in its
/// directory (#824): on Unix the owner must be the process's own uid, on Windows the directory must sit inside the user profile.
/// </summary>
public sealed class MirrorStoreTests
{
    [Fact]
    public void Discard_removes_a_temp_file_the_store_handed_out()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        MirrorStore store = new(Path.Combine(directory.SideDirectory, "mirror"));
        string temp = store.CreateTempFile();
        Assert.True(File.Exists(temp));

        store.Discard(temp);

        Assert.False(File.Exists(temp));
    }

    [Fact]
    public void Discard_leaves_a_published_file_of_the_directory_alone()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        MirrorStore store = new(Path.Combine(directory.SideDirectory, "mirror"));
        _ = store.CreateTempFile();
        string published = Path.Combine(store.Directory, "cisa-kev.json");
        File.WriteAllText(published, "{}");

        store.Discard(published);

        Assert.True(File.Exists(published));
    }

    [Fact]
    public void Discard_leaves_a_file_outside_the_directory_alone()
    {
        using TempRepository directory = TempRepository.CreateNonRepository();
        MirrorStore store = new(Path.Combine(directory.SideDirectory, "mirror"));
        _ = store.CreateTempFile();
        string outside = Path.Combine(directory.SideDirectory, ".tmp-outside");
        File.WriteAllText(outside, "x");

        store.Discard(outside);

        Assert.True(File.Exists(outside));
    }

    // ---- the directory's owner (#824)

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_directory_the_user_owns_is_trusted_and_the_owner_read_names_the_process_as_its_owner()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the owner read is the Unix half of the judgement");
        using TempRepository directory = TempRepository.CreateNonRepository();
        string mirror = Path.Combine(directory.SideDirectory, "mirror");
        _ = Directory.CreateDirectory(mirror);
        File.SetUnixFileMode(mirror, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        MirrorStore store = new(mirror);

        (uint owner, uint process) = Assert.NotNull(MirrorOwner.TryOwner(mirror));

        Assert.Equal(process, owner);
        Assert.Null(store.DirectoryDistrust());
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_directory_another_uid_owns_is_refused_with_the_owner_mismatch_wording()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the owner read is the Unix half of the judgement");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "root owns what it creates, and a root-owned directory is its own");
        // The filesystem root is owned by root and is not writable by group or others on any sane host, so the only judgement
        // left to refuse it is the owner's: the harness needs no chown, and a test run as an ordinary user is not root.
        MirrorStore store = new("/");
        Assert.SkipWhen(
            (File.GetUnixFileMode("/") & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) is not UnixFileMode.None,
            "this host's filesystem root is writable by group or others, so the write-bit judgement answers first");

        (uint owner, uint process) = Assert.NotNull(MirrorOwner.TryOwner("/"));
        string? distrust = store.DirectoryDistrust();

        Assert.NotEqual(process, owner);
        Assert.Equal($"the mirror directory / is owned by uid {owner}, not by this user (uid {process})", distrust);
    }

    // #1219: the owner read does not follow a link at the final component. A link the user made to the root-owned
    // filesystem root answers the link's own owner, the process, never the root it names: a following read would answer
    // uid 0 there, and a link swapped in after the store's link check would be judged by its target.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void The_owner_read_of_a_final_component_link_names_the_links_own_owner_not_its_targets()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the owner read is the Unix half of the judgement");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "root owns the link and the target alike");
        using TempRepository directory = TempRepository.CreateNonRepository();
        string link = Path.Combine(directory.SideDirectory, "mirror-link");
        _ = Directory.CreateSymbolicLink(link, "/");

        (uint owner, uint process) = Assert.NotNull(MirrorOwner.TryOwner(link));

        Assert.Equal(process, owner);
    }

    [Fact]
    public void An_owner_read_of_a_path_that_does_not_exist_cannot_answer()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the owner read is the Unix half of the judgement");
        using TempRepository directory = TempRepository.CreateNonRepository();

        // The null is what the store turns into the refusal "could not be judged: the owner read failed": the store never
        // trusts a directory it could not judge.
        Assert.Null(MirrorOwner.TryOwner(Path.Combine(directory.SideDirectory, "vanished")));
    }

    [Fact]
    public void A_directory_that_vanished_is_never_judged_trusted_by_the_store()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the owner read is the Unix half of the judgement");
        using TempRepository directory = TempRepository.CreateNonRepository();

        // The store-level wording "the mirror directory <path> could not be judged: the owner read failed" is unreachable
        // through the public judgement: the write-bit read (File.GetUnixFileMode) runs before the owner read and raises on a
        // path that does not exist, so no state reaches the owner read with a stat that fails (the callers also judge only a
        // directory that exists). The closest honest seam is pinned: the judgement of a vanished directory does not answer
        // null (trusted) - it raises - and the owner read's own null is the row above.
        MirrorStore store = new(Path.Combine(directory.SideDirectory, "vanished"));

        _ = Assert.ThrowsAny<IOException>(() => store.DirectoryDistrust());
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void A_writable_by_others_directory_is_still_refused_by_the_write_bits_before_the_owner_is_read()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the write bits are the Unix half of the judgement");
        using TempRepository directory = TempRepository.CreateNonRepository();
        string mirror = Path.Combine(directory.SideDirectory, "mirror");
        _ = Directory.CreateDirectory(mirror);
        File.SetUnixFileMode(mirror, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherWrite);

        Assert.Equal(
            $"the mirror directory {mirror} is writable by group or others",
            new MirrorStore(mirror).DirectoryDistrust());
    }

    // ---- Windows: the profile-prefix stance (#824), platform-skipped elsewhere

    [Fact]
    public void On_Windows_a_mirror_inside_the_user_profile_is_trusted()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the profile-prefix stance is the Windows half of the judgement");
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.Null(new MirrorStore(Path.Combine(profile, ".cache", "sy11a-deps")).DirectoryDistrust());
        Assert.Null(new MirrorStore(Path.Combine(profile.ToUpperInvariant(), ".cache", "sy11a-deps")).DirectoryDistrust());
        Assert.Null(new MirrorStore(profile).DirectoryDistrust());
    }

    [Fact]
    public void On_Windows_a_mirror_outside_the_user_profile_is_refused_and_a_sibling_prefix_is_outside()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the profile-prefix stance is the Windows half of the judgement");
        string profile = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        string sibling = Path.Combine(profile + "-other", "sy11a-deps");
        string root = Path.Combine(Path.GetPathRoot(profile)!, "shared-cache", "sy11a-deps");

        Assert.Equal(
            $"the mirror directory {sibling} is outside the user profile {profile}",
            new MirrorStore(sibling).DirectoryDistrust());
        Assert.Equal(
            $"the mirror directory {root} is outside the user profile {profile}",
            new MirrorStore(root).DirectoryDistrust());
    }
}
