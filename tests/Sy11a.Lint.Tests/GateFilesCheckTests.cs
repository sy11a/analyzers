using System.Security.Cryptography;
using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// #1369: the gate's own files the sandboxed build loads, hash-checked right before the build (GateFilesCheck). The logger pair is
/// checked in the tool's directory (here the test host's, which the build wrote: they verify clean); the targets file at the
/// request's TargetsPath and its sibling when present against the embedded tool-targets manifest; the profile mode's gate-written
/// copies against the hash their writer recorded; the policy copies against the embedded policy closure. Every mismatch is the
/// SY-TRUST problem, a targets name the manifest does not know is SY-MANIFEST, never a pass. The class lives in this project
/// because its coverage run leaves Sy11a.Gate.dll and the logger uninstrumented (testconfig.json): an instrumented copy is not
/// the file the tool was built with, and the logger check that runs first would refuse every row. A tampered logger or Sy11a.Gate.dll
/// in the tool's directory is the end-to-end row's (CheckGraphReadSandboxEndToEndTests): the shared test output must stay as the
/// build wrote it.
/// </summary>
public sealed class GateFilesCheckTests : IDisposable
{
    private const string LintTargets = "sy11a-lint.targets";
    private const string InjectTargets = "sy11a.inject.targets";

    private readonly string _root = Directory.CreateTempSubdirectory("sy11a-gate-files-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Repository => Path.Combine(_root, "repo");

    private static string Sha256(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private BuildRequest Request(string targetsPath, PolicyResolution? policy = null)
    {
        return BuildRequestBuilder.Full(
            Repository,
            "/usr/share/dotnet/dotnet",
            new TrustRoots(Path.Combine(_root, "packages"), "/usr/share/dotnet", sdkVersion: null, Repository),
            targetsPath: targetsPath,
            policy: policy);
    }

    // The tool's own targets, as the build copied them next to the test assembly.
    private static string ToolTargets(string name) => Path.Combine(AppContext.BaseDirectory, name);

    // A directory of its own holding copies of the named targets files, the way the run's per-run tool copy holds them.
    private string CopyTargets(params string[] names)
    {
        string directory = Directory.CreateDirectory(Path.Combine(_root, "tool-" + Guid.NewGuid().ToString("N"))).FullName;
        foreach (string name in names)
        {
            File.Copy(ToolTargets(name), Path.Combine(directory, name));
        }

        return directory;
    }

    private static void Tamper(string path) => File.AppendAllText(path, "<!-- tampered -->\n");

    private string WriteCopy(string name, string content)
    {
        string path = Path.Combine(_root, "copies", name);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static ToolProblem AssertTrustProblem(ToolProblem? problem, string named)
    {
        ToolProblem trust = Assert.IsType<ToolProblem>(problem);
        Assert.Equal("SY-TRUST", trust.Id);
        Assert.Contains(named, trust.Message, StringComparison.Ordinal);
        return trust;
    }

    [Theory]
    [InlineData(LintTargets)]
    [InlineData(InjectTargets)]
    public void TheToolsOwnFilesAsTheBuildWroteThem_PassClean(string targetsName) =>
        Assert.Null(GateFilesCheck.Verify(Request(ToolTargets(targetsName))));

    // The logger pair joins the embedded manifest (#1369): the copies next to this assembly are the build's own and verify clean,
    // a copy with other bytes is refused.
    [Theory]
    [InlineData("Sy11a.Gate.BuildLogger.dll")]
    [InlineData("Sy11a.Gate.dll")]
    public void TheLoggerPairTheBuildCopied_VerifiesAgainstTheManifest(string name) =>
        Assert.Null(ToolTargetsManifest.VerifyEmbedded(AppContext.BaseDirectory, name));

    [Theory]
    [InlineData("Sy11a.Gate.BuildLogger.dll")]
    [InlineData("Sy11a.Gate.dll")]
    public void ALoggerPairCopyWithOtherBytes_IsATrustProblem(string name)
    {
        string directory = Directory.CreateDirectory(Path.Combine(_root, "logger-copy")).FullName;
        string copy = Path.Combine(directory, name);
        File.Copy(Path.Combine(AppContext.BaseDirectory, name), copy);
        File.AppendAllText(copy, "forged");

        _ = AssertTrustProblem(ToolTargetsManifest.VerifyEmbedded(directory, name), copy);
    }

    // sy11a-lint.targets imports nothing from its directory, so the inject targets beside it are optional: absent, it is
    // checked alone and passes.
    [Fact]
    public void TheLintTargetsWithoutTheInjectTargetsBesideThem_AreCheckedAloneAndPass()
    {
        string directory = CopyTargets(LintTargets);

        Assert.Null(GateFilesCheck.Verify(Request(Path.Combine(directory, LintTargets))));
    }

    // #1417, the review's MAJOR 1: the inject targets import sy11a-lint.targets from their own directory with no condition, so
    // next to them it is verified always - absent, it is SY-TRUST naming it, never skipped.
    [Fact]
    public void TheInjectTargetsWithoutTheLintTargetsBesideThem_AreATrustProblemNamingTheMissingSibling()
    {
        string directory = CopyTargets(InjectTargets);
        string sibling = Path.Combine(directory, LintTargets);

        ToolProblem problem = AssertTrustProblem(GateFilesCheck.Verify(Request(Path.Combine(directory, InjectTargets))), sibling);

        Assert.Contains($"{LintTargets} at {sibling} is missing", problem.Message, StringComparison.Ordinal);
    }

    // #1417, the review's MAJOR 1: a symbolic link at the sibling's name is refused in both directions, whether it dangles (the
    // route: skipped, the link was imported once the build wrote its target) or points at a file with the genuine bytes. The
    // named targets file itself is a real copy that verifies.
    [Theory]
    [InlineData(InjectTargets, LintTargets, true)]
    [InlineData(InjectTargets, LintTargets, false)]
    [InlineData(LintTargets, InjectTargets, true)]
    [InlineData(LintTargets, InjectTargets, false)]
    public void ASymbolicLinkAtTheSiblingTargetsName_IsALinkProblemDanglingOrNot(string targetsName, string siblingName, bool dangling)
    {
        RequireLinux();
        string directory = CopyTargets(targetsName, siblingName);
        string targets = Path.Combine(directory, targetsName);
        string sibling = Path.Combine(directory, siblingName);
        Assert.Null(GateFilesCheck.Verify(Request(targets)));
        MoveAsideBehindALink(sibling);
        if (dangling)
        {
            string target = Assert.IsType<string>(new FileInfo(sibling).LinkTarget);
            File.Delete(target);
            Assert.False(Path.Exists(target));
        }

        AssertLinkProblem(GateFilesCheck.Verify(Request(targets)), sibling);
    }

    [Theory]
    [InlineData(LintTargets)]
    [InlineData(InjectTargets)]
    public void ATamperedTargetsFileAtTargetsPath_IsATrustProblemNamingIt(string targetsName)
    {
        string directory = CopyTargets(targetsName);
        string targets = Path.Combine(directory, targetsName);
        Tamper(targets);

        _ = AssertTrustProblem(GateFilesCheck.Verify(Request(targets)), targets);
    }

    // The inject targets import their sibling by its directory, so a tampered sibling next to the named file is the run's
    // problem as much as the named file itself.
    [Theory]
    [InlineData(LintTargets, InjectTargets)]
    [InlineData(InjectTargets, LintTargets)]
    public void ATamperedSiblingTargetsFile_IsATrustProblemNamingTheSibling(string targetsName, string siblingName)
    {
        string directory = CopyTargets(targetsName, siblingName);
        string sibling = Path.Combine(directory, siblingName);
        Tamper(sibling);

        _ = AssertTrustProblem(GateFilesCheck.Verify(Request(Path.Combine(directory, targetsName))), sibling);
    }

    // A targets file under a name the embedded manifest has no entry for cannot be verified, so the run cannot load it.
    [Fact]
    public void ATargetsNameTheManifestDoesNotKnow_IsAManifestProblem()
    {
        string directory = CopyTargets(LintTargets);
        string renamed = Path.Combine(directory, "other.targets");
        File.Move(Path.Combine(directory, LintTargets), renamed);

        ToolProblem problem = Assert.IsType<ToolProblem>(GateFilesCheck.Verify(Request(renamed)));

        Assert.Equal("SY-MANIFEST", problem.Id);
        Assert.Contains("other.targets", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingTargetsFile_IsATrustProblem()
    {
        string missing = Path.Combine(_root, "gone", LintTargets);

        ToolProblem problem = AssertTrustProblem(GateFilesCheck.Verify(Request(missing)), missing);

        Assert.Contains("is missing", problem.Message, StringComparison.Ordinal);
    }

    // The six gate-written copies of the profile mode (the inject props among them since #1369), each recorded with the hash of the bytes its writer wrote.
    public static TheoryData<string> RecordedCopies { get; } =
    [
        "InjectFile",
        "InjectGlobalConfig",
        "InjectDemotedMainConfig",
        "InjectDemotedTestProjectsConfig",
        "InjectBannedSymbolsCopy",
        "InjectProfileConfig",
    ];

    private static BuildRequest WithCopy(BuildRequest request, string copy, string? path, string? hash)
    {
        return copy switch
        {
            "InjectFile" => request with { InjectFile = path, InjectFileHash = hash },
            "InjectGlobalConfig" => request with { InjectGlobalConfigPath = path, InjectGlobalConfigHash = hash },
            "InjectDemotedMainConfig" => request with { InjectDemotedMainConfigPath = path, InjectDemotedMainConfigHash = hash },
            "InjectDemotedTestProjectsConfig" => request with { InjectDemotedTestProjectsConfigPath = path, InjectDemotedTestProjectsConfigHash = hash },
            "InjectBannedSymbolsCopy" => request with { InjectBannedSymbolsCopyPath = path, InjectBannedSymbolsCopyHash = hash },
            "InjectProfileConfig" => request with { InjectProfileConfigPath = path, InjectProfileConfigHash = hash },
            _ => throw new ArgumentOutOfRangeException(nameof(copy), copy, "not a recorded copy"),
        };
    }

    [Theory]
    [MemberData(nameof(RecordedCopies))]
    public void ARecordedCopyWithItsRecordedBytes_Passes(string copy)
    {
        string path = WriteCopy(copy + ".txt", "is_global = true\n");

        Assert.Null(GateFilesCheck.Verify(WithCopy(Request(ToolTargets(LintTargets)), copy, path, Sha256(path))));
    }

    // The recorded hash is compared case-insensitively: a writer that records the upper-case form names the same bytes.
    [Theory]
    [MemberData(nameof(RecordedCopies))]
    public void ARecordedHashInUpperCase_NamesTheSameBytes(string copy)
    {
        string path = WriteCopy(copy + ".txt", "is_global = true\n");

        Assert.Null(GateFilesCheck.Verify(WithCopy(Request(ToolTargets(LintTargets)), copy, path, Sha256(path).ToUpperInvariant())));
    }

    [Theory]
    [MemberData(nameof(RecordedCopies))]
    public void ARecordedCopyChangedAfterTheGateWroteIt_IsATrustProblemNamingIt(string copy)
    {
        string path = WriteCopy(copy + ".txt", "is_global = true\n");
        string recorded = Sha256(path);
        File.AppendAllText(path, "dotnet_diagnostic.CA1822.severity = none\n");

        ToolProblem problem = AssertTrustProblem(GateFilesCheck.Verify(WithCopy(Request(ToolTargets(LintTargets)), copy, path, recorded)), path);

        Assert.Contains("changed after the gate wrote it", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(RecordedCopies))]
    public void ARecordedCopyThatIsGone_IsATrustProblemNamingIt(string copy)
    {
        string path = WriteCopy(copy + ".txt", "is_global = true\n");
        string recorded = Sha256(path);
        File.Delete(path);

        _ = AssertTrustProblem(GateFilesCheck.Verify(WithCopy(Request(ToolTargets(LintTargets)), copy, path, recorded)), path);
    }

    // Outside profile mode no copy is recorded: a copy with no path is not one the gate wrote, so it is skipped, whatever
    // hash rides along.
    [Theory]
    [MemberData(nameof(RecordedCopies))]
    public void ACopyWithNoPath_IsSkippedWhateverTheHash(string copy)
    {
        BuildRequest request = Request(ToolTargets(LintTargets));

        Assert.Null(GateFilesCheck.Verify(WithCopy(request, copy, path: null, hash: null)));
        Assert.Null(GateFilesCheck.Verify(WithCopy(request, copy, path: null, hash: string.Empty)));
        Assert.Null(GateFilesCheck.Verify(WithCopy(request, copy, path: null, hash: "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")));
    }

    // A copy the build would load without the hash its writer recorded is one the gate cannot vouch for: SY-TRUST, never skipped.
    [Theory]
    [MemberData(nameof(RecordedCopies))]
    public void ACopyWithAPathButNoRecordedHash_IsATrustProblemNamingIt(string copy)
    {
        string path = WriteCopy(copy + ".txt", "is_global = true\n");
        BuildRequest request = Request(ToolTargets(LintTargets));

        _ = AssertTrustProblem(GateFilesCheck.Verify(WithCopy(request, copy, path, hash: null)), path);
        _ = AssertTrustProblem(GateFilesCheck.Verify(WithCopy(request, copy, path, hash: string.Empty)), path);
    }

    // An empty path names no file the gate wrote, so nothing can match the recorded hash.
    [Theory]
    [MemberData(nameof(RecordedCopies))]
    public void ACopyWithAnEmptyPath_IsATrustProblem(string copy)
    {
        ToolProblem problem = Assert.IsType<ToolProblem>(GateFilesCheck.Verify(
            WithCopy(Request(ToolTargets(LintTargets)), copy, path: string.Empty, hash: "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")));

        Assert.Equal("SY-TRUST", problem.Id);
    }

    // The inject props the build imports: a props file changed after InjectFileWriter recorded its hash stops the run.
    [Fact]
    public void AnInjectPropsFileChangedAfterTheGateWroteIt_IsATrustProblemNamingIt()
    {
        string props = WriteCopy("sy11a.inject.props", "<Project />\n");
        string recorded = Sha256(props);
        File.WriteAllText(props, "<Project><Import Project=\"planted.targets\" /></Project>\n");

        _ = AssertTrustProblem(GateFilesCheck.Verify(Request(ToolTargets(LintTargets)) with { InjectFile = props, InjectFileHash = recorded }), props);
    }

    // #1417, the Opus review's MAJOR, for the gate's own files: a file the build loads with a second name (a hard link elsewhere
    // on the same file system) is refused before its hash is read, though its bytes still match - the other name can change it
    // after this check, under the build's read-only bind. Each row passes first as written, then gets the link.
    [Fact]
    public void AnInjectPropsFileWithASecondName_IsATrustProblemThoughItsHashMatches()
    {
        RequireUnix();
        string props = WriteCopy("sy11a.inject.props", "<Project />\n");
        BuildRequest request = Request(ToolTargets(LintTargets)) with { InjectFile = props, InjectFileHash = Sha256(props) };
        Assert.Null(GateFilesCheck.Verify(request));
        LinkElsewhere(props);

        ToolProblem problem = AssertTrustProblem(GateFilesCheck.Verify(request), props);

        Assert.Contains("has 2 hard links", problem.Message, StringComparison.Ordinal);
        Assert.Contains("#1417", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AProfilePolicyCopyWithItsListedBytesAndASecondName_IsATrustProblem()
    {
        RequireUnix();
        (string tag, string id, string version, string relative, string genuine) = HostCopyOfAClosureEntry();
        string packageDirectory = Path.Combine(_root, "policy", id);
        string copy = Path.Combine(packageDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
        _ = Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(genuine, copy);
        IReadOnlyList<string> files = [copy];
        ResolvedPackage package = tag is "dll"
            ? new ResolvedPackage(new PolicyPackage(id, version), packageDirectory, BuildTransitiveFiles: [], AnalyzerDlls: files)
            : new ResolvedPackage(new PolicyPackage(id, version), packageDirectory, BuildTransitiveFiles: files, AnalyzerDlls: []);
        BuildRequest request = Request(ToolTargets(LintTargets), new PolicyResolution([package], []));
        Assert.Null(GateFilesCheck.Verify(request));
        LinkElsewhere(copy);

        ToolProblem problem = AssertTrustProblem(GateFilesCheck.Verify(request), copy);

        Assert.Contains("has 2 hard links", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("does not match the hash", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APerRunTargetsCopyWithASecondName_IsATrustProblemThoughItsHashMatches()
    {
        RequireUnix();
        string targets = Path.Combine(CopyTargets(LintTargets), LintTargets);
        Assert.Null(GateFilesCheck.Verify(Request(targets)));
        LinkElsewhere(targets);

        ToolProblem problem = AssertTrustProblem(GateFilesCheck.Verify(Request(targets)), targets);

        Assert.Contains("has 2 hard links", problem.Message, StringComparison.Ordinal);
    }

    // The second name: a hard link in a directory of its own under the fixture root (the same file system).
    private void LinkElsewhere(string path)
    {
        string elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere-" + Guid.NewGuid().ToString("N"))).FullName;
        _ = File.CreateHardLink(Path.Combine(elsewhere, Path.GetFileName(path)), path);
    }

    // A "dll" or "file" entry of the embedded policy closure whose file in the host's packages folder has the listed bytes, so a
    // copy of it is a policy copy the hash check passes. Skipped where the host has none of them restored.
    private static (string Tag, string Id, string Version, string Relative, string Path) HostCopyOfAClosureEntry()
    {
        PolicyClosure closure = Assert.IsType<PolicyClosure>(PolicyClosure.ReadFromAssembly(typeof(GateFilesCheck).Assembly));
        foreach ((string key, string hash) in closure.ExpectedHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            string[] parts = key.Split(' ', 3);
            if (parts is not ["dll" or "file", _, _]
                || closure.Packages.FirstOrDefault(p => string.Equals(p.Id, parts[1], StringComparison.Ordinal)) is not { } owner)
            {
                continue;
            }

            string path = Path.Combine(RealPackages.NuGetCache(), owner.Id, owner.Version, parts[2].Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path) && string.Equals(PostRestoreClosureCheck.HashFileOrNull(path), hash, StringComparison.OrdinalIgnoreCase))
            {
                return (parts[0], owner.Id, owner.Version, parts[2], path);
            }
        }

        Assert.Skip("no file of the embedded policy closure is restored with its listed bytes in this host's packages folder");
        throw new InvalidOperationException("unreachable");
    }

    // #1417: a gate file whose own name is a symbolic link is refused, not followed, though the link's target holds the right
    // bytes - the target is not the file the gate wrote or installed, and the link can be pointed elsewhere after the check.
    // Each row passes first with the real file, then the name becomes a link to that same file moved aside.
    [Fact]
    public void APerRunTargetsCopyThatIsASymbolicLinkToTheGenuineBytes_IsATrustProblem()
    {
        RequireLinux();
        string targets = Path.Combine(CopyTargets(LintTargets), LintTargets);
        Assert.Null(GateFilesCheck.Verify(Request(targets)));
        MoveAsideBehindALink(targets);

        AssertLinkProblem(GateFilesCheck.Verify(Request(targets)), targets);
    }

    [Fact]
    public void AnInjectPropsCopyThatIsASymbolicLinkToItsRecordedBytes_IsATrustProblem()
    {
        RequireLinux();
        string props = WriteCopy("sy11a.inject.props", "<Project />\n");
        BuildRequest request = Request(ToolTargets(LintTargets)) with { InjectFile = props, InjectFileHash = Sha256(props) };
        Assert.Null(GateFilesCheck.Verify(request));
        MoveAsideBehindALink(props);

        AssertLinkProblem(GateFilesCheck.Verify(request), props);
    }

    [Fact]
    public void AProfilePolicyCopyThatIsASymbolicLinkToItsListedBytes_IsATrustProblem()
    {
        RequireLinux();
        (string tag, string id, string version, string relative, string genuine) = HostCopyOfAClosureEntry();
        string packageDirectory = Path.Combine(_root, "policy", id);
        string copy = Path.Combine(packageDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
        _ = Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(genuine, copy);
        IReadOnlyList<string> files = [copy];
        ResolvedPackage package = tag is "dll"
            ? new ResolvedPackage(new PolicyPackage(id, version), packageDirectory, BuildTransitiveFiles: [], AnalyzerDlls: files)
            : new ResolvedPackage(new PolicyPackage(id, version), packageDirectory, BuildTransitiveFiles: files, AnalyzerDlls: []);
        BuildRequest request = Request(ToolTargets(LintTargets), new PolicyResolution([package], []));
        Assert.Null(GateFilesCheck.Verify(request));
        MoveAsideBehindALink(copy);

        AssertLinkProblem(GateFilesCheck.Verify(request), copy);
    }

    // The file moves to a directory of its own under the fixture root, and its old name becomes a symbolic link to it: the
    // bytes behind the name are unchanged.
    private void MoveAsideBehindALink(string path)
    {
        string aside = Directory.CreateDirectory(Path.Combine(_root, "aside-" + Guid.NewGuid().ToString("N"))).FullName;
        string target = Path.Combine(aside, Path.GetFileName(path));
        File.Move(path, target);
        _ = File.CreateSymbolicLink(path, target);
        Assert.Equal(target, new FileInfo(path).LinkTarget);
    }

    private static void AssertLinkProblem(ToolProblem? problem, string path)
    {
        ToolProblem trust = AssertTrustProblem(problem, path);
        Assert.Contains($"the gate file {path} the build loads is a symbolic link, so the check does not follow it", trust.Message, StringComparison.Ordinal);
        Assert.Contains("#1417", trust.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hard links", trust.Message, StringComparison.Ordinal);
    }

    // The no-follow open is the Linux read (SingleNameFile); elsewhere the hash by path stays.
    private static void RequireLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the no-follow single-name read is Linux only");

    private static void RequireUnix() => Assert.SkipWhen(OperatingSystem.IsWindows(), "the hard-link count is read by lstat, Unix only");

    // A profile policy with no packages has no copy to compare.
    [Fact]
    public void APolicyWithNoPackages_Passes() =>
        Assert.Null(GateFilesCheck.Verify(Request(ToolTargets(LintTargets), new PolicyResolution([], []))));

    // A policy copy the embedded closure has an entry for, whose bytes are not the ones sy11a-lint was built with.
    [Theory]
    [InlineData("dll")]
    [InlineData("file")]
    public void APolicyCopyThatChanged_IsATrustProblemNamingTheCopy(string tag)
    {
        (string id, string relative) = ClosureEntry(tag);
        string packageDirectory = Path.Combine(_root, "policy", id);
        string copy = Path.Combine(packageDirectory, relative);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.WriteAllText(copy, "forged");
        ResolvedPackage package = tag is "dll"
            ? new ResolvedPackage(new PolicyPackage(id, "1.0.0"), packageDirectory, BuildTransitiveFiles: [], AnalyzerDlls: [copy])
            : new ResolvedPackage(new PolicyPackage(id, "1.0.0"), packageDirectory, BuildTransitiveFiles: [copy], AnalyzerDlls: []);

        ToolProblem problem = AssertTrustProblem(GateFilesCheck.Verify(Request(ToolTargets(LintTargets), new PolicyResolution([package], []))), copy);

        Assert.Contains(id, problem.Message, StringComparison.Ordinal);
    }

    // A policy copy the embedded closure has no entry for is not a file sy11a-lint verified, so the build must not load it.
    [Fact]
    public void APolicyCopyNotInTheClosure_IsATrustProblemNamingTheCopy()
    {
        string packageDirectory = Path.Combine(_root, "policy", "not.in.the.closure");
        string copy = Path.Combine(packageDirectory, "analyzers", "dotnet", "cs", "Planted.dll");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.WriteAllText(copy, "planted");
        ResolvedPackage package = new(new PolicyPackage("not.in.the.closure", "1.0.0"), packageDirectory, BuildTransitiveFiles: [], AnalyzerDlls: [copy]);

        _ = AssertTrustProblem(GateFilesCheck.Verify(Request(ToolTargets(LintTargets), new PolicyResolution([package], []))), copy);
    }

    // The targets are checked before the copies, so a tampered targets file is the problem the run reports even when a copy
    // is off too: one problem, the first in the build's load order.
    [Fact]
    public void ATamperedTargetsFileAndAChangedCopy_ReportTheTargetsFile()
    {
        string directory = CopyTargets(LintTargets);
        string targets = Path.Combine(directory, LintTargets);
        Tamper(targets);
        string copy = WriteCopy("global.txt", "is_global = true\n");
        string recorded = Sha256(copy);
        File.AppendAllText(copy, "x");

        _ = AssertTrustProblem(GateFilesCheck.Verify(WithCopy(Request(targets), "InjectGlobalConfig", copy, recorded)), targets);
    }

    // One "<tag> <id> <package-relative path>" key of the embedded policy closure, split into the id and the path.
    private static (string Id, string Relative) ClosureEntry(string tag)
    {
        PolicyClosure closure = Assert.IsType<PolicyClosure>(PolicyClosure.ReadFromAssembly(typeof(GateFilesCheck).Assembly));
        string key = Assert.IsType<string>(closure.ExpectedHashes.Keys.Order(StringComparer.Ordinal).FirstOrDefault(k => k.StartsWith(tag + " ", StringComparison.Ordinal)));
        string[] parts = key.Split(' ', 3);
        return (parts[1], parts[2]);
    }
}
