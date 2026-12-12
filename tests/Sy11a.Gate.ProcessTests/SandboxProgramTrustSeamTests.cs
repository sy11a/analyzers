using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;
using static Sy11a.Gate.ProcessTests.SandboxProgramScratch;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// <see cref="SandboxProgramTrust.Resolve(string, string)"/> (#961) through its ownership seam: the owner and the mode of a path are the
/// one thing a test user cannot fake — a root-owned file, a root-owned writable directory — so the branches of the check
/// that no host shape reaches are driven here through <see cref="SandboxProgramTrust.OwnershipRead"/>. The seam answers
/// EVERY ownership read (the resolved real file, the directories of the candidate's own name, the directories of its real
/// path), so one answer per row names the level that refuses: the write bit of the resolved file, of a directory of its
/// real path and of a directory of the candidate's own name; the wrong owner of the same three; the unreadable path of each
/// of them; and the failure of the read itself, which is a refusal naming the failure by its type, never an exception that
/// reaches the caller. A host whose libc exports no plain `stat` refuses the whole resolution with the limitation stated
/// above the walk — the seam raises the P/Invoke failures such a host raises. The candidate is a symlink into a directory
/// of its own, so the two chains differ and a refusal names the chain it came from. The seam is static and leaks into
/// every test that runs after it: every row that sets it puts it back to null before it returns, and the class's dispose
/// puts it back too. The PATH and the current directory are process wide and are put back. Unix only; the exact refusal
/// messages are Linux's. The other half of #995 item 7 — the
/// fatal failures of the read keep propagating instead of being refused — has no row here: the runtime's own fatal types
/// (an out-of-memory, a stack overflow, an access violation, the corrupted-state kinds) are reserved, and the gate's own
/// policy (CA2201, MA0012) bans raising them in test code. A type of that family is that family for the check's rule, but
/// the policy reads the base type as well, so the row would need a suppression — and a suppression is not a test.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class SandboxProgramTrustSeamTests : IDisposable
{
    // S_IWOTH (0002 octal): the write bit of others; the group's one is the scratch tree's.
    private const uint OtherWrite = 0b0_000_010;

    private readonly SandboxProgramScratch _scratch = new("sy11a-trust-seam-");

    private readonly string _hostPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

    public SandboxProgramTrustSeamTests()
    {
        _scratch.PlantRealFile();
        _ = File.CreateSymbolicLink(_scratch.Candidate, _scratch.RealFile);
    }

    public void Dispose() => _scratch.Dispose();

    // The seam's answer for the paths the row names and the root-owned, clean answer for every other path.
    private static Func<string, (uint Uid, uint Mode)?> Seam(params (string Path, (uint Uid, uint Mode)? Answer)[] answers)
    {
        Dictionary<string, (uint Uid, uint Mode)?> table = answers.ToDictionary(
            answer => answer.Path,
            answer => answer.Answer,
            StringComparer.Ordinal);
        return path => table.TryGetValue(path, out (uint Uid, uint Mode)? answer) ? answer : (RootUid, CleanMode);
    }

    private static (uint Uid, uint Mode)? Owned(uint uid, uint mode) => (uid, mode);

    // The resolution with the seam answering: the seam is put back to null before the row continues, so a failing
    // assertion cannot leave it set for the next test.
    private SandboxProgramResolution ResolveWith(Func<string, (uint Uid, uint Mode)?> read)
    {
        SandboxProgramTrust.OwnershipRead = read;
        try
        {
            return SandboxProgramTrust.Resolve("bwrap", _scratch.Checkout);
        }
        finally
        {
            SandboxProgramTrust.OwnershipRead = null;
        }
    }

    // The path and the wording of one of the three levels the walk reads: a directory of the candidate's own name, the
    // resolved real file and a directory of the real path. The article of the directories' wording is the message's own.
    private string PathOf(string chain)
    {
        return chain switch
        {
            "name" => _scratch.PlantBin,
            "file" => _scratch.RealFile,
            _ => _scratch.RealBin,
        };
    }

    private static string SubjectOf(string chain, string article)
    {
        return chain switch
        {
            "name" => $"{article} directory of the sandbox program's name",
            "file" => "the sandbox program",
            _ => $"{article} directory of the sandbox program",
        };
    }

    // The resolution with the candidate's directory on the PATH and the seam answering: it is refused, the refusal holds
    // every fragment, and the planted program never started.
    private void AssertRefusal(Func<string, (uint Uid, uint Mode)?> read, params string[] fragments)
    {
        RequireLinux();
        ProcessStateScope.SetPath(_scratch.PlantBin);

        _ = RefusedBy(ResolveWith(read), fragments);
        Assert.False(File.Exists(_scratch.Marker), "the resolution started the planted bwrap");
    }

    // The seam is null by default — the production path is the real libc read — and the shipped gate never sets it: the
    // seam is internal, so only an assembly the gate names can reach it, and the production resolution leaves it alone.
    [Fact]
    public void TheOwnershipSeam_IsNullByDefault_AndTheShippedGateNeverSetsIt()
    {
        Assert.Null(SandboxProgramTrust.OwnershipRead);

        // The seam is not on the gate's public surface: it is internal, so only a friend of the assembly can set it.
        Assert.Null(typeof(SandboxProgramTrust).GetProperty("OwnershipRead", BindingFlags.Public | BindingFlags.Static));
        Assert.NotNull(typeof(SandboxProgramTrust).GetProperty("OwnershipRead", BindingFlags.NonPublic | BindingFlags.Static));

        // The friends: the project that drives the seam here, and the gate's pre-existing grants. The row does not pin
        // that no other assembly is a friend: a grant to another test project is a change of the seam's reach, and the
        // seam's reach is the gate's own list to decide.
        string[] granted = [.. typeof(SandboxProgramTrust).Assembly
            .GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(attribute => attribute.AssemblyName.Split(',')[0])
            .Order(StringComparer.Ordinal),];
        Assert.Contains("Sy11a.Gate.ProcessTests", granted, StringComparer.Ordinal);
        Assert.Contains("Sy11a.Gate.Tests", granted, StringComparer.Ordinal);
        Assert.Contains("Sy11a.Lint", granted, StringComparer.Ordinal);

        RequireLinux();
        Assert.True(File.Exists("/usr/bin/true") || File.Exists("/bin/true"), "this host holds neither /usr/bin/true nor /bin/true");
        ProcessStateScope.SetPath(_hostPath);

        SandboxProgramResolution resolution = SandboxProgramTrust.Resolve("true", _scratch.Checkout);

        Assert.Null(resolution.Refused);
        Assert.Null(SandboxProgramTrust.OwnershipRead);
    }

    // The success path, reachable without a root-owned fixture: a root-owned, clean chain passes, and the resolution
    // answers the candidate — the lexical name the callers start — not the real path behind it.
    [Fact]
    public void ARootOwnedChainInAUserDirectory_PassesTheOwnershipCheck()
    {
        RequireLinux();
        ProcessStateScope.SetPath(_scratch.PlantBin);

        SandboxProgramResolution resolution = ResolveWith(Seam());

        Assert.Equal(_scratch.Candidate, resolution.Path, StringComparer.Ordinal);
        Assert.Null(resolution.Refused);
        Assert.False(File.Exists(_scratch.Marker), "the resolution started the planted bwrap");
    }

    // The write bit of a path: the check refuses a file or a directory the group or the others may write to, and the
    // message says which level of which chain carries the bit. The three levels are the ones the walk reads: a directory
    // of the candidate's own name (walk 1), the resolved real file and a directory of the real path (walk 2).
    [Theory]
    [InlineData("name")]
    [InlineData("file")]
    [InlineData("real")]
    public void AWritablePath_IsRefusedByItsWriteBit(string chain)
    {
        string path = PathOf(chain);

        AssertRefusal(
            Seam((path, Owned(RootUid, chain is "name" ? OtherWrite : GroupWrite))),
            path,
            $"{SubjectOf(chain, "a")} is writable by group or others");
    }

    // The wrong owner of a path: the check refuses a file or a directory that is not root-owned, and the message names the
    // owner it found and the level it found it on. The name directory is the #961 attack itself: the walk of the name
    // refuses before the real path is ever read.
    [Theory]
    [InlineData("name")]
    [InlineData("file")]
    [InlineData("real")]
    public void AUserOwnedPath_IsRefusedByItsUid(string chain)
    {
        string path = PathOf(chain);

        AssertRefusal(
            Seam((path, Owned(UserUid, CleanMode))),
            path,
            $"{SubjectOf(chain, "a")} is owned by uid {UserUid.ToString(CultureInfo.InvariantCulture)}, not root (uid 0)");
    }

    // The unreadable path: a read that fails is a refusal too, fail closed — and the message says which level of which
    // chain could not be read.
    [Theory]
    [InlineData("name")]
    [InlineData("file")]
    [InlineData("real")]
    public void AnUnreadablePath_IsRefusedAsUnreadable(string chain)
    {
        string path = PathOf(chain);

        AssertRefusal(
            Seam((path, null)),
            path,
            $"the owner of {SubjectOf(chain, "this")} could not be read (stat failed)");
    }

    // #995 item 7: a failure of the ownership read is a refusal, not a crash of the gate. The refusal names the failure
    // by its type — never by the message of the exception, whose wording is not the check's own — and no exception
    // reaches the caller: the resolution answers, or the row fails here.
    [Fact]
    public void AFailedOwnershipRead_IsRefusedByItsFailureType()
    {
        AssertRefusal(
            _ => throw new InvalidOperationException("the ownership read failed"),
            _scratch.Candidate,
            "the stat call failed with InvalidOperationException");
    }

    // A host whose libc exports no plain `stat` — glibc older than 2.33 exports no plain `stat`, and a libc-less host
    // exports nothing — refuses the whole resolution with the limitation stated above the walk, never a crash of the
    // gate. The seam is the way in: the read it stands for is the P/Invoke that fails on such a host.
    [Theory]
    [InlineData("dll")]
    [InlineData("entry")]
    public void AHostWithoutThePlainStatExport_IsRefusedWithTheLimitationText(string failure)
    {
        Func<string, (uint Uid, uint Mode)?> read = failure is "dll"
            ? _ => throw new DllNotFoundException("libc")
            : _ => throw new EntryPointNotFoundException("stat");

        AssertRefusal(read, _scratch.Candidate, "needs libc's stat, which this host does not export");
    }

    // The resolution under another program's name (#979: docker and tar; #1042: git and gh): the same rules, and the
    // refusal names the program that was refused and not a sandbox. The program is planted under its own name next to
    // the scratch's bwrap - a link to the same real file, so the three chains are the ones the bwrap rows walk - and is
    // looked up by that name; the description is the name followed by "executable", as the callers word it.
    private SandboxProgramResolution ResolveDescribedWith(Func<string, (uint Uid, uint Mode)?> read, string programName)
    {
        _ = File.CreateSymbolicLink(Path.Combine(_scratch.PlantBin, programName), _scratch.RealFile);
        ProcessStateScope.SetPath(_scratch.PlantBin);
        SandboxProgramTrust.OwnershipRead = read;
        try
        {
            return SandboxProgramTrust.Resolve(programName, _scratch.Checkout, programName + " executable");
        }
        finally
        {
            SandboxProgramTrust.OwnershipRead = null;
        }
    }

    [Theory]
    [InlineData("name", "tar", "a directory of the tar executable's name is owned by uid")]
    [InlineData("file", "tar", "the tar executable is owned by uid")]
    [InlineData("real", "docker", "a directory of the docker executable is owned by uid")]
    public void ADescribedProgram_IsRefusedWithItsOwnNounAtEveryLevel(string chain, string programName, string fragment)
    {
        RequireLinux();
        string path = PathOf(chain);

        SandboxProgramResolution resolution = ResolveDescribedWith(Seam((path, Owned(UserUid, CleanMode))), programName);

        Assert.Null(resolution.Path);
        Assert.NotNull(resolution.Refused);
        Assert.Contains(path, resolution.Refused, StringComparison.Ordinal);
        Assert.Contains(fragment, resolution.Refused, StringComparison.Ordinal);
        Assert.DoesNotContain("sandbox program", resolution.Refused, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("write")]
    [InlineData("unreadable")]
    public void ADescribedProgram_IsRefusedByTheWriteBitAndByAnUnreadablePathWithItsOwnNoun(string condition)
    {
        RequireLinux();
        (uint Uid, uint Mode)? answer = condition is "write" ? Owned(RootUid, GroupWrite) : null;

        SandboxProgramResolution resolution = ResolveDescribedWith(Seam((_scratch.RealFile, answer)), "tar");

        Assert.NotNull(resolution.Refused);
        string expected = condition is "write"
            ? "the tar executable is writable by group or others"
            : "the owner of the tar executable could not be read (stat failed)";
        Assert.Contains(expected, resolution.Refused, StringComparison.Ordinal);
        Assert.DoesNotContain("sandbox program", resolution.Refused, StringComparison.Ordinal);
    }

    [Fact]
    public void ADescribedProgram_OnAHostWithoutTheStatExport_NamesItsOwnCheck()
    {
        RequireLinux();

        SandboxProgramResolution resolution = ResolveDescribedWith(
            _ => throw new EntryPointNotFoundException("stat"),
            "docker");

        Assert.NotNull(resolution.Refused);
        Assert.Contains("the docker executable owner check needs libc's stat", resolution.Refused, StringComparison.Ordinal);
    }

    [Fact]
    public void ADescribedProgram_FailedReadIsRefusedNamingTheProgram()
    {
        RequireLinux();

        SandboxProgramResolution resolution = ResolveDescribedWith(
            _ => throw new InvalidOperationException("the ownership read failed"),
            "tar");

        Assert.NotNull(resolution.Refused);
        Assert.Contains("the owner of the tar executable could not be read (the stat call failed with InvalidOperationException)", resolution.Refused, StringComparison.Ordinal);
    }

    [Fact]
    public void ABlankDescription_IsRejected()
        => _ = Assert.Throws<ArgumentException>(() => SandboxProgramTrust.Resolve("bwrap", _scratch.Checkout, " "));
}
