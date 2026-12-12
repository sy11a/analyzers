using System.Runtime.InteropServices;
using Sy11a.Gate.FileTree;

namespace Sy11a.Gate.Tests;

/// <summary>
/// #995 item 4: the variant of the gate's stat read (the kernel's newfstatat through libc's <c>syscall</c>, what a glibc older
/// than 2.33 answers with when it exports no plain <c>stat</c>). The fallback itself cannot be forced on a host whose libc
/// exports the plain symbol — the import binds once per process — so these rows call the PRODUCTION variant directly
/// (<c>UnixStat.TryVariant</c>, which uses the production entry point, syscall numbers, flags and struct offsets) and pin the
/// claim the fallback rests on: it answers the SAME uid, gid, mode and size as the gate's plain read, for a file, for the file
/// behind a link and for the link itself, and fails for a path that is not there. They would not catch a deleted fallback arm;
/// they do catch a wrong flag, offset, syscall number or entry point in the production variant, which the host's own plain
/// export masks. The tests declare no copy of the layout.
/// </summary>
public sealed class UnixStatVariantTests
{
    private static void RequireDeclaredArchitecture()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the read is Linux's libc stat");
        Assert.SkipUnless(
            RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64,
            "the struct layout is declared for x64 and arm64 only");
    }

    [Fact]
    public void TheVariant_AnswersTheSameOwnerGroupAndModeAsTheGatesStat_ForAFileAndForTheFileBehindALink()
    {
        RequireDeclaredArchitecture();
        using TempDirectory root = new();
        string target = root.WriteFile("target.txt", "content");
        string link = root.Combine("link.txt");
        TestLinks.FileLink(link, target);

        foreach (string path in new[] { target, link, root.Path })
        {
            UnixStat.PathFacts? variant = UnixStat.TryVariant(path, follow: true);
            (uint Uid, uint Gid, uint Mode)? gate = UnixStat.TryStatWithGroup(path);

            _ = Assert.NotNull(variant);
            _ = Assert.NotNull(gate);
            Assert.Equal((variant.Value.Uid, variant.Value.Gid, variant.Value.Mode), gate.Value);
        }

        // The size of the file is the size of its content, not a neighbouring field.
        Assert.Equal(7L, UnixStat.TryVariant(target, follow: true)!.Value.Size);
        Assert.Equal(7L, UnixStat.TryVariant(link, follow: true)!.Value.Size);
    }

    [Fact]
    public void TheVariantWithNoFollow_AnswersTheSameModeAndSizeAsTheGatesLstat_ForTheLinkItself()
    {
        RequireDeclaredArchitecture();
        using TempDirectory root = new();
        string target = root.WriteFile("target.txt", "content");
        string link = root.Combine("link.txt");
        TestLinks.FileLink(link, target);

        UnixStat.PathFacts? variant = UnixStat.TryVariant(link, follow: false);
        (uint Mode, long Size)? gate = UnixStat.TryLStat(link);

        _ = Assert.NotNull(variant);
        _ = Assert.NotNull(gate);
        Assert.Equal((variant.Value.Mode, variant.Value.Size), gate.Value);
        Assert.Equal("a symbolic link", UnixStat.KindWord(variant.Value.Mode), StringComparer.Ordinal);

        // The followed variant of the same link names the regular file behind it: the two flag values differ.
        UnixStat.PathFacts? followed = UnixStat.TryVariant(link, follow: true);
        _ = Assert.NotNull(followed);
        Assert.True(UnixStat.IsRegular(followed.Value.Mode));
    }

    [Fact]
    public void TheVariantAndTheGatesRead_BothFailForAPathThatIsNotThere()
    {
        RequireDeclaredArchitecture();
        using TempDirectory root = new();
        string missing = root.Combine("missing.txt");

        Assert.Null(UnixStat.TryVariant(missing, follow: true));
        Assert.Null(UnixStat.TryVariant(missing, follow: false));
        Assert.Null(UnixStat.TryStatWithGroup(missing));
        Assert.Null(UnixStat.TryLStat(missing));
    }

    // The owner and group the kernel reports for the process itself, read from /proc/self/status (the file-system ids, the
    // ones a created file takes): the variant's uid and gid are checked against a source that does not go through the
    // gate's own stat, so a wrong field offset that happens to agree with the plain read on both is still caught.
    private static (uint Uid, uint Gid) ProcessFileSystemIds()
    {
        string[] lines = File.ReadAllLines("/proc/self/status");
        return (FileSystemId(lines, "Uid:"), FileSystemId(lines, "Gid:"));
    }

    // The fourth number of the line (real, effective, saved, file system).
    private static uint FileSystemId(string[] lines, string prefix)
    {
        string line = Assert.Single(lines, candidate => candidate.StartsWith(prefix, StringComparison.Ordinal));
        string[] fields = line[prefix.Length..].Trim().Split('\t');
        return uint.Parse(fields[3], System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public void TheVariantUidAndGid_OfAFileTheProcessCreated_AreTheIdsOfProcSelfStatus()
    {
        RequireDeclaredArchitecture();
        Assert.SkipUnless(File.Exists("/proc/self/status"), "the ids are read from /proc");
        using TempDirectory root = new();
        string file = root.WriteFile("owned.txt", "content");
        (uint uid, uint gid) = ProcessFileSystemIds();

        UnixStat.PathFacts? variant = UnixStat.TryVariant(file, follow: true);

        _ = Assert.NotNull(variant);
        Assert.Equal(uid, variant.Value.Uid);
        Assert.Equal(gid, variant.Value.Gid);
    }
}
