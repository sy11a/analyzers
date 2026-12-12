using System.Runtime.Versioning;
using Sy11a.Gate.GitProcess;
using static Sy11a.Gate.ProcessTests.SandboxProgramScratch;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// <see cref="SandboxProgramTrust.Resolve(string, string)"/> (#961, #995) through its ownership seam, with a candidate whose final component
/// chains through a link of a directory of its own: the candidate <c>plant/bwrap</c> is a symlink to <c>hop/bwrap-hop</c>,
/// which is a symlink to <c>real/bwrap-real</c>. The three directories are three different levels, so every answer of the
/// seam names exactly one level and the refusal says which one it came from.
/// #995 item 2: the two shapes the issue names — a root-owned name directory with a uid-1000 real file, and a real parent
/// with group write — each refused at its own level, with the exact wording of that level (the wording is what tells the
/// level apart: the last hop's directory is the real parent as well, so a refusal that came from the hops' walk would word
/// it differently). #995 item 5: the directory of an INTERMEDIATE hop is checked too. The seam is static and every row puts
/// it back before it returns; the class's dispose puts it back too. The PATH and the current directory are process wide and
/// are put back. Unix only; the exact refusal messages are Linux's.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class SandboxProgramTrustLinkChainTests : IDisposable
{
    private readonly SandboxProgramScratch _scratch = new("sy11a-trust-chain-");

    private string HopBin => Path.Combine(_scratch.Base, "hop");

    private string HopLink => Path.Combine(HopBin, "bwrap-hop");

    public SandboxProgramTrustLinkChainTests()
    {
        _scratch.PlantRealFile();
        _ = Directory.CreateDirectory(HopBin);
        _ = File.CreateSymbolicLink(HopLink, _scratch.RealFile);
        _ = File.CreateSymbolicLink(_scratch.Candidate, HopLink);
    }

    public void Dispose() => _scratch.Dispose();

    // The resolution with a seam that answers the named paths and root-owned, clean for every other path. The paths the
    // seam was asked about are recorded, so a row can show which levels the walk actually read before it refused.
    private SandboxProgramResolution ResolveWith(List<string> reads, params (string Path, uint Uid, uint Mode)[] answers)
    {
        Dictionary<string, (uint Uid, uint Mode)> table = answers.ToDictionary(
            answer => answer.Path,
            answer => (answer.Uid, answer.Mode),
            StringComparer.Ordinal);
        SandboxProgramTrust.OwnershipRead = path =>
        {
            reads.Add(path);
            return table.TryGetValue(path, out (uint Uid, uint Mode) answer) ? answer : (RootUid, CleanMode);
        };
        try
        {
            return SandboxProgramTrust.Resolve("bwrap", _scratch.Checkout);
        }
        finally
        {
            SandboxProgramTrust.OwnershipRead = null;
        }
    }

    // The resolution with the candidate's directory on the PATH and the seam answering as named: it is refused with exactly
    // this message, the paths the walk must have read were read, and the planted program never started.
    private void AssertRefused((string Path, uint Uid, uint Mode) answer, string message, params string[] expectedReads)
    {
        RequireLinux();
        ProcessStateScope.SetPath(_scratch.PlantBin);
        List<string> reads = [];

        SandboxProgramResolution resolution = ResolveWith(reads, answer);

        Assert.Null(resolution.Path);
        Assert.Equal(message, resolution.Refused, StringComparer.Ordinal);
        Assert.All(expectedReads, expected => Assert.Contains(expected, reads, StringComparer.Ordinal));
        Assert.False(File.Exists(_scratch.Marker), "the resolution started the planted bwrap");
    }

    // #995 item 2, the first shape: the name directory is root-owned and clean, the real file is a uid-1000 file. The
    // refusal is the real file's own (the exact wording of the "real file" level), so the check that reads the resolved
    // file's owner is the one that refused; the name directory was read first and passed. Without the real-file check no
    // other level reads the file itself (the directory walks read directories only), so the resolution would answer the
    // candidate and the row fails on the null path.
    [Fact]
    public void ARootOwnedNameDirectoryWithAUidRealFile_IsRefusedAtTheRealFile()
    {
        AssertRefused(
            (_scratch.RealFile, UserUid, CleanMode),
            $"{_scratch.RealFile}: the sandbox program is owned by uid 1000, not root (uid 0)",
            _scratch.PlantBin,
            _scratch.RealFile);
    }

    // #995 item 2, the second shape: a real parent with group write. The refusal is the real path's directory walk
    // (the wording without "link chain"): the last hop of the chain is the real file, so the hops' walk reads the same
    // directory too, but it comes later and words the directory as one of the link chain. The exact message therefore
    // fails when the real path's own directory walk is removed — the resolution would still be refused, by the hops' walk,
    // in the other words.
    [Fact]
    public void ARealParentWithGroupWrite_IsRefusedAtTheRealPathDirectory()
    {
        AssertRefused(
            (_scratch.RealBin, RootUid, GroupWrite),
            $"{_scratch.RealBin}: a directory of the sandbox program is writable by group or others",
            _scratch.RealFile);
    }

    // #995 item 5: the directory of an intermediate hop. The directory is on neither the candidate's own name chain nor
    // the real path's chain, so only the walk of the hops can refuse it, with the link-chain wording. Without that walk
    // the chain passes and the row fails on the null path.
    [Theory]
    [InlineData("owner")]
    [InlineData("write")]
    public void AnIntermediateHopInAUserControlledDirectory_IsRefused(string shape)
    {
        (uint uid, uint mode, string condition) = shape is "owner"
            ? (UserUid, CleanMode, "is owned by uid 1000, not root (uid 0)")
            : (RootUid, GroupWrite, "is writable by group or others");

        AssertRefused((HopBin, uid, mode), $"{HopBin}: a directory of the sandbox program's link chain {condition}");
    }

    // The other side of item 5: a chain of hops through root-owned, clean directories passes, and the resolution answers
    // the candidate — the lexical name — with the hops' directories read on the way.
    [Fact]
    public void ARootOwnedChainThroughAHop_PassesAndAnswersTheCandidate() => AssertAnswersReading(HopBin);

    // The resolution with every seam answer root-owned and clean: it answers the candidate, the planted program never
    // started, and the named directory was read on the way.
    private void AssertAnswersReading(string readDirectory)
    {
        RequireLinux();
        ProcessStateScope.SetPath(_scratch.PlantBin);
        List<string> reads = [];

        SandboxProgramResolution resolution = ResolveWith(reads);

        Assert.Equal(_scratch.Candidate, resolution.Path, StringComparer.Ordinal);
        Assert.Null(resolution.Refused);
        Assert.Contains(readDirectory, reads, StringComparer.Ordinal);
        Assert.False(File.Exists(_scratch.Marker), "the resolution started the planted bwrap");
    }

    // #995 item 5, directory links: the candidate links to a file reached through a DIRECTORY symlink (via/dir -> real).
    // The directory `via` that holds the directory link is on neither the candidate's name chain, the real path's chain
    // nor the hops' directories (the hop resolves to the real directory), so only the walk of the followed links reads it.
    private string ViaDir => Path.Combine(_scratch.Base, "via");

    private void LinkCandidateThroughADirectoryLink()
    {
        _ = Directory.CreateDirectory(ViaDir);
        _ = Directory.CreateSymbolicLink(Path.Combine(ViaDir, "dir"), _scratch.RealBin);
        File.Delete(_scratch.Candidate);
        _ = File.CreateSymbolicLink(_scratch.Candidate, Path.Combine(ViaDir, "dir", "bwrap-real"));
    }

    // The directory holding the directory link is user-controlled: the user swaps the link between the check and the exec,
    // so it is refused, with the message naming that directory. Without the walk of the followed links the chain passes
    // and the row fails on the null path.
    [Theory]
    [InlineData("owner")]
    [InlineData("write")]
    public void ADirectoryLinkInAUserControlledDirectory_IsRefused(string shape)
    {
        LinkCandidateThroughADirectoryLink();
        (uint uid, uint mode, string condition) = shape is "owner"
            ? (UserUid, CleanMode, "is owned by uid 1000, not root (uid 0)")
            : (RootUid, GroupWrite, "is writable by group or others");

        AssertRefused((ViaDir, uid, mode), $"{ViaDir}: a directory of the sandbox program's link chain {condition}");
    }

    // The other side: the same shape in root-owned, clean directories is answered, and the directory of the directory link
    // was read on the way.
    [Fact]
    public void ADirectoryLinkInACleanDirectory_PassesAndAnswersTheCandidate()
    {
        LinkCandidateThroughADirectoryLink();
        AssertAnswersReading(ViaDir);
    }

    private string NestDir => Path.Combine(_scratch.Base, "nest");

    // #1042: a nested directory link: via/dir -> nest/dir2, and nest/dir2 -> real. The directory `nest` that holds the
    // second directory link is on no name chain of the candidate; only the walk of the links the second resolution
    // followed reads it, so a user-writable `nest` (the user swaps dir2 between the check and the exec) is refused.
    [Theory]
    [InlineData("owner")]
    [InlineData("write")]
    public void ANestedDirectoryLinkInAUserControlledDirectory_IsRefused(string shape)
    {
        _ = Directory.CreateDirectory(ViaDir);
        _ = Directory.CreateDirectory(NestDir);
        _ = Directory.CreateSymbolicLink(Path.Combine(NestDir, "dir2"), _scratch.RealBin);
        _ = Directory.CreateSymbolicLink(Path.Combine(ViaDir, "dir"), Path.Combine(NestDir, "dir2"));
        File.Delete(_scratch.Candidate);
        _ = File.CreateSymbolicLink(_scratch.Candidate, Path.Combine(ViaDir, "dir", "bwrap-real"));
        (uint uid, uint mode, string condition) = shape is "owner"
            ? (UserUid, CleanMode, "is owned by uid 1000, not root (uid 0)")
            : (RootUid, GroupWrite, "is writable by group or others");

        AssertRefused((NestDir, uid, mode), $"{NestDir}: a directory of the sandbox program's link chain {condition}");
    }

    // #1042: the kernel applies a `..` AFTER following a directory link, so `via/dir/../bwrap2` runs real/../bwrap2 while
    // a lexical collapse would check via/bwrap2. Both files exist, so the lexical walk finds a file and passes; the
    // refusal names the link and its target.
    [Fact]
    public void ALinkTargetWithADotDotAfterANamedSegment_IsRefusedNamingTheLink()
    {
        RequireLinux();
        ProcessStateScope.SetPath(_scratch.PlantBin);
        _ = Directory.CreateDirectory(ViaDir);
        _ = Directory.CreateSymbolicLink(Path.Combine(ViaDir, "dir"), _scratch.RealBin);
        File.WriteAllText(Path.Combine(ViaDir, "bwrap2"), "x");
        File.WriteAllText(Path.Combine(_scratch.Base, "bwrap2"), "x");
        File.Delete(_scratch.Candidate);
        string target = Path.Combine(ViaDir, "dir", "..", "bwrap2");
        _ = File.CreateSymbolicLink(_scratch.Candidate, target);

        SandboxProgramResolution resolution = ResolveWith([]);

        _ = RefusedBy(resolution, _scratch.Candidate, target, "'..' that follows a named segment");
        Assert.False(File.Exists(_scratch.Marker), "the resolution started the planted bwrap");
    }

    // The other side: a chain without any `..`, and a relative link whose `..` leads the target (resolved from the
    // link's own, already resolved directory), still pass.
    [Fact]
    public void ALeadingDotDotLinkTarget_StillPassesAndAnswersTheCandidate()
    {
        File.Delete(_scratch.Candidate);
        _ = File.CreateSymbolicLink(_scratch.Candidate, Path.Combine("..", "real", "bwrap-real"));
        AssertAnswersReading(_scratch.RealBin);
    }

    // #1042: a leading `..` in a link reached through a directory link is resolved from the PHYSICAL parent (the link's
    // directory is resolved first), not the lexical one: via/dir -> deep/real, and deep/real/x -> ../real2/bwrap is
    // deep/real2/bwrap, while the lexical via/../real2/bwrap (base/real2/bwrap) also exists. The physical one is read.
    [Fact]
    public void ALeadingDotDotBehindADirectoryLink_ResolvesFromThePhysicalParent()
    {
        RequireLinux();
        ProcessStateScope.SetPath(_scratch.PlantBin);
        string deepReal = Path.Combine(_scratch.Base, "deep", "real");
        string physical = Path.Combine(_scratch.Base, "deep", "real2");
        string lexical = Path.Combine(_scratch.Base, "real2");
        _ = Directory.CreateDirectory(deepReal);
        _ = Directory.CreateDirectory(physical);
        _ = Directory.CreateDirectory(lexical);
        File.WriteAllText(Path.Combine(physical, "bwrap"), "x");
        File.WriteAllText(Path.Combine(lexical, "bwrap"), "x");
        _ = File.CreateSymbolicLink(Path.Combine(deepReal, "x"), Path.Combine("..", "real2", "bwrap"));
        _ = Directory.CreateDirectory(ViaDir);
        _ = Directory.CreateSymbolicLink(Path.Combine(ViaDir, "dir"), deepReal);
        File.Delete(_scratch.Candidate);
        _ = File.CreateSymbolicLink(_scratch.Candidate, Path.Combine(ViaDir, "dir", "x"));
        List<string> reads = [];

        SandboxProgramResolution resolution = ResolveWith(reads);

        Assert.Equal(_scratch.Candidate, resolution.Path, StringComparer.Ordinal);
        Assert.Contains(physical, reads, StringComparer.Ordinal);
        Assert.DoesNotContain(lexical, reads, StringComparer.Ordinal);
    }

    // A candidate that loops is never answered as a path: a looping link is no file to the lookup, and nothing ever
    // reaches a start. (The link budget itself is spent only by a chain the kernel still resolves, so a loop is stopped
    // by the lookup before the trust check; the row pins that the loop is not trusted either way.)
    [Fact]
    public void ALoopingCandidate_IsNeverAnsweredAsAPath()
    {
        RequireLinux();
        ProcessStateScope.SetPath(_scratch.PlantBin);
        File.Delete(_scratch.Candidate);
        string loopB = Path.Combine(HopBin, "loop-b");
        _ = File.CreateSymbolicLink(loopB, _scratch.Candidate);
        _ = File.CreateSymbolicLink(_scratch.Candidate, loopB);

        SandboxProgramResolution resolution = ResolveWith([]);

        Assert.Null(resolution.Path);
        Assert.False(File.Exists(_scratch.Marker), "the resolution started the planted bwrap");
    }

    // The kernel's own limit on the links one path resolution follows (Linux refuses the 41st with ELOOP), spelled here
    // and not read from the production constant, so a change of that constant is what the rows catch.
    private const int KernelLinkLimit = 40;

    // The candidate becomes a chain of exactly `links` symbolic links ending at the real file: the candidate is the first
    // link, the others are named in the hop directory.
    private void PlantChainOfLinks(int links)
    {
        File.Delete(_scratch.Candidate);
        string next = _scratch.RealFile;
        for (int index = links - 1; index >= 1; index--)
        {
            string hop = Path.Combine(HopBin, "chain-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _ = File.CreateSymbolicLink(hop, next);
            next = hop;
        }

        _ = File.CreateSymbolicLink(_scratch.Candidate, next);
    }

    // The link budget of the resolution (FollowChain spends one unit per followed link): a chain of exactly the budget's
    // size (40, the kernel's own limit) is still resolved and answered. A budget one short would refuse it, so the row
    // fails on an off-by-one in the counter or in the limit.
    [Fact]
    public void AChainOfExactlyTheLinkBudget_IsStillResolvedAndAnswersTheCandidate()
    {
        PlantChainOfLinks(KernelLinkLimit);

        AssertAnswersReading(HopBin);
    }

    // One link more than the budget is never answered as a path, whoever stops it first (the kernel's ELOOP in the lookup
    // or the walk's spent budget), and the planted program never starts.
    [Fact]
    public void AChainOneLinkOverTheLinkBudget_IsNeverAnsweredAsAPath()
    {
        RequireLinux();
        ProcessStateScope.SetPath(_scratch.PlantBin);
        PlantChainOfLinks(KernelLinkLimit + 1);

        SandboxProgramResolution resolution = ResolveWith([]);

        Assert.Null(resolution.Path);
        Assert.False(File.Exists(_scratch.Marker), "the resolution started the planted bwrap");
    }
}
