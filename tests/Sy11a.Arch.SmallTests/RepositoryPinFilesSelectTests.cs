using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// <see cref="RepositoryPinFiles.Select"/> (#1419), the per-entry decision of the pin's git listing kept apart from git and
/// the disk: an entry empty or repeated, or untracked under bin/ or obj/, is skipped without a probe; a name with U+FFFD
/// (no valid UTF-8) refuses before the probe; the probe of the entry's full path keeps it (there), drops it (gone) or
/// refuses the pin (unreadable), and the first refusal ends the listing. No git, no disk: the listing, the tracked set and
/// the probe are the row's own, and the probe records every full path it is asked about. The fake root "/repo" is only
/// spelled, never read (CombineUnderRoot is lexical).
/// </summary>
public sealed class RepositoryPinFilesSelectTests
{
    private const string Root = "/repo";

    private const string Unreadable = "lstat failed with errno 13: x";

    // The listing run through Select over the fake root with `tracked` as the tracked set; `answer` gives the probe's answer
    // per full path. The full paths probed, in order, come back with the result.
    private static (IReadOnlyList<string> Paths, string? Refusal, List<string> Probed) Run(
        IEnumerable<string> listed,
        Func<string, (bool There, string? Unreadable)> answer,
        params string[] tracked)
    {
        List<string> probed = [];
        (IReadOnlyList<string> paths, string? refusal) = RepositoryPinFiles.Select(
            Root,
            listed,
            new HashSet<string>(tracked, StringComparer.Ordinal),
            fullPath =>
            {
                probed.Add(fullPath);
                return answer(fullPath);
            });
        return (paths, refusal, probed);
    }

    // Every probed path is there.
    private static (IReadOnlyList<string> Paths, string? Refusal, List<string> Probed) RunAllThere(IEnumerable<string> listed, params string[] tracked)
        => Run(listed, static _ => (true, null), tracked);

    // Rows 1 and 10: an empty entry and "/" (empty once its slash is trimmed) are skipped unprobed; "dir/" is kept as "dir".
    [Fact]
    public void EmptyEntriesAreSkippedAndATrailingSlashIsTrimmed()
    {
        (IReadOnlyList<string> paths, string? refusal, List<string> probed) = RunAllThere([string.Empty, "/", "dir/"]);

        Assert.Null(refusal);
        Assert.Equal(["dir"], paths);
        _ = Assert.Single(probed);
    }

    // Row 2: an entry listed twice (tracked and untracked, or "dir" and "dir/") is probed and kept once.
    [Fact]
    public void ARepeatedEntryIsProbedOnce()
    {
        (IReadOnlyList<string> paths, _, List<string> probed) = RunAllThere(["a.txt", "a.txt", "dir", "dir/"]);

        Assert.Equal(["a.txt", "dir"], paths);
        Assert.Equal(2, probed.Count);
    }

    // Row 3: untracked entries with a whole bin or obj segment are build output: skipped, never probed.
    [Fact]
    public void UntrackedBuildOutputIsSkippedUnprobed()
    {
        (IReadOnlyList<string> paths, string? refusal, List<string> probed) = RunAllThere(["bin/App.dll", "src/obj/project.assets.json"]);

        Assert.Null(refusal);
        Assert.Empty(paths);
        Assert.Empty(probed);
    }

    // Rows 4 and 5: a TRACKED file under obj/ is committed state, probed and kept; an untracked ordinary entry is probed too.
    [Fact]
    public void ATrackedObjFileAndAnUntrackedSourceAreProbedAndKept()
    {
        (IReadOnlyList<string> paths, _, List<string> probed) = RunAllThere(["obj/X.cs", "src/New.cs"], "obj/X.cs");

        Assert.Equal(["obj/X.cs", "src/New.cs"], paths);
        Assert.Equal(2, probed.Count);
    }

    // Row 6: a name holding U+FFFD (git's bytes that are no UTF-8, decoded) refuses with no probe at all.
    [Fact]
    public void ANameThatIsNoUtf8_RefusesWithoutAProbe()
    {
        const string Bad = "bad�.txt";

        (IReadOnlyList<string> paths, string? refusal, List<string> probed) = RunAllThere([Bad, "a.txt"], Bad);

        Assert.Empty(paths);
        Assert.Equal(Bad + " cannot be read or stat'ed: its name is not valid UTF-8 (#1419)", refusal);
        Assert.Empty(probed);
    }

    // Rows 7 and 8: there with no reason keeps the entry; neither there nor a reason (gone) drops it, with no refusal.
    [Fact]
    public void APresentEntryIsKeptAndAGoneOneDropped()
    {
        (IReadOnlyList<string> paths, string? refusal, List<string> probed) = Run(
            ["kept.txt", "gone.txt"],
            static fullPath => (fullPath.EndsWith("kept.txt", StringComparison.Ordinal), null));

        Assert.Null(refusal);
        Assert.Equal(["kept.txt"], paths);
        Assert.Equal(2, probed.Count);
    }

    // Row 9: an unreadable answer refuses in RepositoryPin's words, with no paths, and the entries after it are not probed.
    [Fact]
    public void AnUnreadableEntry_RefusesAndEndsTheListing()
    {
        (IReadOnlyList<string> paths, string? refusal, List<string> probed) = Run(
            ["a.txt", "locked/f.txt", "z.txt"],
            static fullPath => fullPath.EndsWith("locked/f.txt", StringComparison.Ordinal) ? (false, Unreadable) : (true, null));

        Assert.Empty(paths);
        Assert.Equal("locked/f.txt cannot be read or stat'ed: " + Unreadable, refusal);
        Assert.Equal(2, probed.Count);
    }

    // Row 11: the probe is asked about the entry's full path under the root (PathHelper.CombineUnderRoot).
    [Fact]
    public void TheProbeGetsTheFullPathUnderTheRoot()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fake root is a Unix path");

        (_, _, List<string> probed) = RunAllThere(["src/a.cs", "dir/"]);

        Assert.Equal(["/repo/src/a.cs", "/repo/dir"], probed);
    }

    // Row 12: a null listing, tracked set or probe throws; a null root throws once an entry reaches the probe.
    [Fact]
    public void NullArgumentsThrow()
    {
        HashSet<string> tracked = [with(StringComparer.Ordinal)];

        _ = Assert.Throws<ArgumentNullException>(() => RepositoryPinFiles.Select(Root, null!, tracked, static _ => (true, null)));
        _ = Assert.Throws<ArgumentNullException>(() => RepositoryPinFiles.Select(Root, ["a.txt"], null!, static _ => (true, null)));
        _ = Assert.Throws<ArgumentNullException>(() => RepositoryPinFiles.Select(Root, ["a.txt"], tracked, null!));
        _ = Assert.Throws<ArgumentNullException>(() => RepositoryPinFiles.Select(null!, ["a.txt"], tracked, static _ => (true, null)));
    }
}
