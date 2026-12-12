using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// <see cref="SandboxProgramTrust.Resolve(string, string)"/> (#961): the ownership check of the program that IS a gate boundary. A
/// candidate found on a trusted PATH entry (#951: absolute, outside the repository and the current directory) runs only
/// when both its chains — the directory of the candidate's own name and the resolved real path — are root-owned with no
/// group/world-write bit: a <c>bwrap</c> planted in a user-writable directory is refused by the uid of that directory,
/// before anything starts, and the first candidate that refuses stops the lookup (no scan on to a later entry). A program
/// no trusted entry holds is not a refusal: both members of <see cref="SandboxProgramResolution"/> are null. The one pass
/// row uses the host's own root-owned <c>/usr/bin</c> (a root-owned symlink fixture cannot be built without root; the
/// symlink semantics are pinned by the symlink-plant refusal and the dangling/looping rows instead). The PATH and the
/// current directory are process wide and are put back; the control starts the bare name and shows the fixture is hostile.
/// Unix only; the exact refusal messages are Linux's (elsewhere the check refuses with the stat limitation instead).
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class SandboxProgramTrustTests : IDisposable
{
    private readonly SandboxProgramScratch _scratch = new("sy11a-trust-");

    private string PlantBin => Path.Combine(_scratch.Base, "plant", "bin");

    // The bwrap planted in /tmp itself, the one file of the class that lives outside its own directory.
    private string? _tmpPlant;

    public void Dispose()
    {
        RemoveTmpPlant();
        _scratch.Dispose();
    }

    // The planted /tmp/bwrap is removed on dispose: /tmp is shared with every other program of the host, and a file left
    // there would be the next run's plant.
    private void RemoveTmpPlant()
    {
        if (_tmpPlant is null)
        {
            return;
        }

        try
        {
            File.Delete(_tmpPlant);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        _tmpPlant = null;
    }

    // The hostile plant: an executable bwrap script that leaves the marker when anything starts it.
    private string PlantExecutableBwrap(string directory)
    {
        _ = Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "bwrap");
        File.WriteAllText(path, "#!/bin/sh\n: > '" + _scratch.Marker + "'\nexit 0\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    // The uid this test process runs as, the way a test can read it without starting anything (the BCL has no uid API).
    private static uint CurrentUid()
    {
        foreach (string line in File.ReadAllLines("/proc/self/status"))
        {
            if (line.StartsWith("Uid:", StringComparison.Ordinal))
            {
                return uint.Parse(line["Uid:".Length..].Trim().Split('\t')[0], CultureInfo.InvariantCulture);
            }
        }

        throw new InvalidOperationException("the uid of this process could not be read from /proc/self/status");
    }

    // The host's own root-owned entry and the true on it, resolved the way BuildSandboxProbe.ResolveTrueExecutable
    // picks its fixed candidates: /usr/bin/true first, else /bin/true. A host with neither cannot carry the pass row.
    private static (string Entry, string TruePath)? RootOwnedTrueOnThisHost()
    {
        foreach (string entry in (string[])["/usr/bin", "/bin"])
        {
            if (File.Exists(Path.Combine(entry, "true")))
            {
                return (entry, Path.Combine(RealPath.Of(entry), "true"));
            }
        }

        return null;
    }

    // The resolution of "bwrap" is refused (no path, a refusal) and the refusal holds every fragment; the refusal is
    // returned for the row's own further checks.
    private string ResolveRefused(params string[] fragments) =>
        SandboxProgramScratch.RefusedBy(SandboxProgramTrust.Resolve("bwrap", _scratch.Checkout), fragments);

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the exact refusal messages are the Linux ownership check's");

    private static void StartBare(string name)
    {
        using Process process = Process.Start(
            new ProcessStartInfo(name) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })
            ?? throw new InvalidOperationException("the bare name did not start");
        process.WaitForExit();
    }

    [Fact]
    public void Control_TheBareBwrapNameOnThePlantedPathRunsThePlant()
    {
        _ = PlantExecutableBwrap(PlantBin);
        ProcessStateScope.SetPath(PlantBin);

        StartBare("bwrap");

        Assert.True(File.Exists(_scratch.Marker), "the fixture is not hostile: the bare name did not start the planted bwrap");
    }

    // The pass row: a root-owned chain is what passes, not a merely trusted entry. The host's own /usr/bin (or /bin)
    // alone on the PATH holds the root-owned `true`, and the resolution answers it as the candidate path.
    [Fact]
    public void TheHostsRootOwnedTrue_IsAnsweredByItsPathAndNotRefused()
    {
        RequireLinux();
        (string entry, string truePath)? hostTrue = RootOwnedTrueOnThisHost();
        Assert.True(hostTrue is not null, "this host holds neither /usr/bin/true nor /bin/true");
        ProcessStateScope.SetPath(hostTrue.Value.entry);

        SandboxProgramResolution resolution = SandboxProgramTrust.Resolve("true", _scratch.Checkout);

        Assert.Equal(hostTrue.Value.truePath, resolution.Path, StringComparer.Ordinal);
        Assert.Null(resolution.Refused);
    }

    // The #961 plant: a user-owned directory a #951-trusted entry points at. The candidate's own directory chain is
    // walked first, so the uid of that directory refuses — even though the host's root-owned bwrap sits on a later PATH
    // entry: the first refusing candidate stops the lookup, it never scans on to the clean one. The no-scan half rides
    // on the host holding /usr/bin/bwrap as that later entry: a host without it leaves the row vacuous but green.
    [Fact]
    public void APlainBwrapPlantInAUserOwnedTrustedEntry_IsRefusedByTheUidOfThatDirectory()
    {
        RequireLinux();
        _ = PlantExecutableBwrap(PlantBin);
        ProcessStateScope.SetPath(PlantBin, "/usr/bin");

        _ = ResolveRefused(PlantBin, $"owned by uid {CurrentUid().ToString(CultureInfo.InvariantCulture)}", "not root (uid 0)");

        Assert.False(File.Exists(_scratch.Marker), "the resolution started the planted bwrap");
    }

    // The g31c M1, closed: a bwrap SYMLINK in a user-owned entry pointing at the clean, root-owned /usr/bin/true. The
    // clean real target must not make it pass — walk 1, the candidate's own directory chain, refuses first — and the
    // refusal names the candidate's chain, never the clean target.
    [Fact]
    public void ASymlinkBwrapPlantInAUserOwnedEntry_IsRefusedThoughItsTargetIsTheCleanHostTrue()
    {
        RequireLinux();
        (string entry, string truePath)? hostTrue = RootOwnedTrueOnThisHost();
        Assert.True(hostTrue is not null, "this host holds neither /usr/bin/true nor /bin/true");
        _ = Directory.CreateDirectory(PlantBin);
        _ = File.CreateSymbolicLink(Path.Combine(PlantBin, "bwrap"), hostTrue.Value.truePath);
        ProcessStateScope.SetPath(PlantBin);

        string refused = ResolveRefused(PlantBin, "not root (uid 0)");

        Assert.DoesNotContain(hostTrue.Value.truePath, refused, StringComparison.Ordinal);
        Assert.False(File.Exists(_scratch.Marker), "the resolution started through the symlink plant");
    }

    // A stray write bit on a chain directory refuses. The exact write-bit message needs a root-owned chain first
    // (impossible without root: on a user-owned chain the uid rule fires first), so these rows pin that the answer is
    // REFUSED and that the message is the user-owned chain's uid one.
    [Theory]
    [InlineData("group")]
    [InlineData("world")]
    public void AStrayWriteBitOnAChainDirectory_RefusesTheCandidate(string side)
    {
        RequireLinux();
        string sub = Path.Combine(PlantBin, "sub");
        _ = PlantExecutableBwrap(sub);
        UnixFileMode mode = File.GetUnixFileMode(sub);
        File.SetUnixFileMode(sub, side is "group" ? mode | UnixFileMode.GroupWrite : mode | UnixFileMode.OtherWrite);
        ProcessStateScope.SetPath(sub);

        _ = ResolveRefused(sub, $"owned by uid {CurrentUid().ToString(CultureInfo.InvariantCulture)}");

        Assert.False(File.Exists(_scratch.Marker), "the resolution started the planted bwrap");
    }

    // A dangling final link refuses, never a throw. (On a user-owned chain the walk-1 uid rule fires before the real
    // file's stat could, so the row pins the refusal, not the stat-failed wording.)
    [Fact]
    public void ADanglingBwrapLink_RefusesNeverThrows()
    {
        RequireLinux();
        _ = Directory.CreateDirectory(PlantBin);
        _ = File.CreateSymbolicLink(Path.Combine(PlantBin, "bwrap"), Path.Combine(PlantBin, "missing"));
        ProcessStateScope.SetPath(PlantBin);

        _ = ResolveRefused(PlantBin);

        Assert.False(File.Exists(_scratch.Marker), "the resolution started through the dangling link");
    }

    // A looping final link (a -> b -> a) spends the resolution's link budget and refuses with the budget text, never a
    // throw and never a pass.
    [Fact]
    public void ALoopingBwrapLink_RefusesWithTheLinkBudgetText()
    {
        RequireLinux();
        _ = Directory.CreateDirectory(PlantBin);
        string bwrap = Path.Combine(PlantBin, "bwrap");
        string back = Path.Combine(PlantBin, "loop-back");
        _ = File.CreateSymbolicLink(bwrap, back);
        _ = File.CreateSymbolicLink(back, bwrap);
        ProcessStateScope.SetPath(PlantBin);

        _ = ResolveRefused(bwrap, "could not be resolved");

        Assert.False(File.Exists(_scratch.Marker), "the resolution started through the looping link");
    }

    // Not found is not a refusal: a PATH of dropped (in-repository) and empty entries holds no bwrap, and BOTH members
    // are null — the answer the callers report with their own not-found conditions and ids.
    [Fact]
    public void AProgramNoTrustedEntryHolds_IsNotFoundWithBothMembersNull()
    {
        string hostileBin = Path.Combine(_scratch.Checkout, "bin");
        _ = PlantExecutableBwrap(hostileBin);
        string empty = Directory.CreateDirectory(Path.Combine(_scratch.Base, "empty-bin")).FullName;
        ProcessStateScope.SetPath(hostileBin, empty);

        SandboxProgramResolution resolution = SandboxProgramTrust.Resolve("bwrap", _scratch.Checkout);

        Assert.Null(resolution.Path);
        Assert.Null(resolution.Refused);
        Assert.False(File.Exists(_scratch.Marker), "the resolution started the planted bwrap of the checkout");
    }

    // #995 item 1: the write-bit branch on a real chain, on the host shape a test user cannot create. /tmp is root-owned
    // and world-writable (mode 1777) on this host, so a bwrap planted DIRECTLY in it is refused by the write bit of that
    // directory — the candidate's own name chain reaches /tmp, and the mode bit fires before the file's own check. The
    // plant goes into /tmp itself and not into a subdirectory of it: a subdirectory is user-owned, and the uid rule would
    // fire first and the row would never reach the write bit. The planted file is removed again — /tmp is shared with
    // every other program of the host.
    [Fact]
    public void ABwrapPlantedDirectlyInTmp_IsRefusedByTheWriteBitOfTmp()
    {
        RequireLinux();
        UnixFileMode tmpMode = File.GetUnixFileMode("/tmp");
        Assert.SkipUnless(tmpMode.HasFlag(UnixFileMode.OtherWrite), "this host's /tmp is not world-writable: the row needs the real shape");
        string planted = Path.Combine("/tmp", "bwrap");
        // CreateNew, never WriteAllText after an Exists check: /tmp is every
        // program's directory, and a link swapped in between the check and
        // the write would make the row write through it (Opus delta minor).
        // An IOException is a concurrent plant: skip, never clobber.
        try
        {
            using FileStream _ = new(planted, FileMode.CreateNew, FileAccess.Write);
        }
        catch (IOException)
        {
            Assert.Skip("/tmp/bwrap exists on this host: the row must not touch another program's file");
        }

        _tmpPlant = planted;
        try
        {
            ProcessStateScope.SetPath("/tmp");

            _ = ResolveRefused("/tmp", "is writable by group or others");
        }
        finally
        {
            RemoveTmpPlant();
        }
    }
}
