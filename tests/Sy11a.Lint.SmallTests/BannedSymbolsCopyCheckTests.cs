using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Sy11a.Gate;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The workspace BannedSymbols.txt copy is re-verified at scan time (R-070): the file the build loaded must still be the one the gate
/// validated, or the run fails closed with SY-TRUST.
/// </summary>
public sealed class BannedSymbolsCopyCheckTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sy11a-lint-banned-" + Guid.NewGuid().ToString("N"));

    public BannedSymbolsCopyCheckTests() => _ = Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private InjectPolicy Policy()
    {
        return new(
            [],
            Path.Combine(_root, "sy11a.inject.globalconfig"),
            "0",
            _root,
            [],
            new Dictionary<string, string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
    }

    private static string Sha256(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    // The copy as InjectFileWriter leaves it: read-only for everyone on Unix (issue #478).
    private string WriteCopy(string text)
    {
        string path = Path.Combine(_root, "BannedSymbols.txt");
        File.WriteAllText(path, text);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, ReadOnly);
        }

        return path;
    }

    private const UnixFileMode ReadOnly = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private const string Text = "T:System.Console;no console\n";

    private (InjectPolicy Policy, string Path) DotnetPolicyWithCopy()
    {
        string path = WriteCopy(Text);
        return (Policy().WithBannedSymbolsCopy(path, Sha256(Text)) with { RequireCompileTimeHashes = true }, path);
    }

    private (InjectPolicy Policy, string Path) MsBuildPolicyWithCopy()
    {
        string path = WriteCopy(Text);
        return (Policy().WithBannedSymbolsCopy(path, Sha256(Text)) with { RequireCompileTimeHashes = false }, path);
    }

    private CompiledProject Project(string name, IReadOnlyList<string> additionalFiles, IReadOnlyDictionary<string, string>? hashes = null)
    {
        return new CompiledProject(name, "net10.0", Path.Combine(_root, name + ".sarif"), Path.Combine(_root, name, name + ".csproj"))
        {
            AdditionalFiles = additionalFiles,
            InputFileHashes = hashes ?? new Dictionary<string, string>(StringComparer.Ordinal),
        };
    }

    private static Dictionary<string, string> Hashes(string path, string hash) => new(StringComparer.Ordinal) { [path] = hash };

    [Fact]
    public void NoInjectPolicy_AddsNoProblem()
        => Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(inject: null, []));

    [Fact]
    public void APolicyWithoutACopy_AddsNoProblem()
        => Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(Policy(), []));

    [Fact]
    public void ACopyOfUnchangedBytes_AddsNoProblem()
    {
        InjectPolicy policy = Policy().WithBannedSymbolsCopy(WriteCopy(Text), Sha256(Text));

        Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, []));
    }

    [Fact]
    public void TheHashIsComparedWithoutCase()
    {
        InjectPolicy policy = Policy().WithBannedSymbolsCopy(WriteCopy(Text), Sha256(Text).ToUpperInvariant());

        Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, []));
    }

    [Fact]
    public void ACopyThatChangedAfterTheGateValidatedIt_IsASyTrustProblemNamingBothHashes()
    {
        string validated = Sha256("T:System.Console;no console\n");
        string path = WriteCopy("// nothing is banned any more\n");
        InjectPolicy policy = Policy().WithBannedSymbolsCopy(path, validated);

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, []);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("was modified after the gate validated it", problem.Message, StringComparison.Ordinal);
        Assert.Contains(validated, problem.Message, StringComparison.Ordinal);
        Assert.Contains(Sha256("// nothing is banned any more\n"), problem.Message, StringComparison.Ordinal);
        Assert.Contains(path, problem.Message, StringComparison.Ordinal);
    }

    // The SY-TRUST problem the check raises for the policy and the projects; its message holds `part`.
    private static ToolProblem AssertSyTrustProblem(InjectPolicy policy, IReadOnlyList<CompiledProject> projects, string part)
    {
        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, projects);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(part, problem.Message, StringComparison.Ordinal);
        return problem;
    }

    // The one SY-TRUST problem the scan-time check raises for a copy recorded at `path` that cannot be used.
    private ToolProblem SyTrustProblemForCopyAt(string path)
    {
        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(Policy().WithBannedSymbolsCopy(path, Sha256("x")), []);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        return problem;
    }

    [Fact]
    public void ACopyThatIsGone_IsASyTrustProblemSayingItIsMissing()
    {
        ToolProblem problem = SyTrustProblemForCopyAt(Path.Combine(_root, "absent", "BannedSymbols.txt"));

        Assert.Contains("missing or unreadable", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACopyReplacedByADirectory_IsASyTrustProblemSayingItIsUnreadable()
    {
        string path = Path.Combine(_root, "BannedSymbols.txt");
        _ = Directory.CreateDirectory(path);
        InjectPolicy policy = Policy().WithBannedSymbolsCopy(path, Sha256("x"));

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, []);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
    }

    [Fact]
    public void ACopyBehindASymlink_IsHashedAtItsRealPath()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string real = WriteCopy(Text);
        string link = Path.Combine(_root, "link.txt");
        _ = File.CreateSymbolicLink(link, real);
        InjectPolicy policy = Policy().WithBannedSymbolsCopy(link, Sha256(Text));

        Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, []));
    }

    // ---- issue #478: every compiled project receives the copy; dotnet mode checks the compile-time hash ----

    [Fact]
    public void DotnetMode_ZeroProjects_AddsNoProblem()
        => Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(DotnetPolicyWithCopy().Policy, []));

    [Fact]
    public void DotnetMode_EveryProjectWithTheCopyAndItsMatchingCompileTimeHash_AddsNoProblem()
    {
        (InjectPolicy policy, string path) = DotnetPolicyWithCopy();
        CompiledProject[] projects =
        [
            Project("App", ["other.txt", path], Hashes(path, Sha256(Text))),
            Project("Lib", [path], Hashes(path, Sha256(Text).ToUpperInvariant())),
        ];

        Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, projects));
    }

    [Fact]
    public void AProjectWithoutTheCopyInItsAdditionalFiles_IsASyTrustProblemNamingIt()
    {
        (InjectPolicy policy, string path) = DotnetPolicyWithCopy();
        CompiledProject withCopy = Project("App", [path], Hashes(path, Sha256(Text)));
        CompiledProject without = Project("Lib", [Path.Combine(_root, "Lib", "other.txt")]);

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [withCopy, without]);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains(without.ProjectPath! + " (net10.0): did not receive the copy as an AdditionalFiles input", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(withCopy.ProjectPath!, problem.Message, StringComparison.Ordinal);
    }

    // #1283 minor 4: the project path and target framework the build reported are written out once in the SY-TRUST
    // message (CheckCommand writes it raw to stderr); 4514f939 quoted them raw.
    [Fact]
    public void AHostileProjectPathAndTargetFramework_AreNeutralisedOnce()
    {
        (InjectPolicy policy, _) = DotnetPolicyWithCopy();
        CompiledProject hostile = Project("Lib", []) with { ProjectPath = _root + "/L" + HostileSpelling.Marks + ".csproj", TargetFramework = HostileSpelling.Framework };

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [hostile]);

        Assert.NotNull(problem);
        Assert.Contains(
            $"{_root}/L{HostileSpelling.MarksShown}.csproj ({HostileSpelling.FrameworkShown}): did not receive the copy as an AdditionalFiles input",
            problem.Message,
            StringComparison.Ordinal);
    }

    // #867: ResolveFinal collapses `..` lexically, so an entry spelled through a link before a `..` would look like the copy; it is refused.
    [Fact]
    public void DotnetMode_AnEntrySpelledThroughALinkBeforeADotDot_DoesNotCountAsTheCopy()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlink creation needs privileges on Windows");
        (InjectPolicy policy, string path) = DotnetPolicyWithCopy();
        _ = Directory.CreateDirectory(Path.Combine(_root, "a", "b"));
        _ = Directory.CreateSymbolicLink(Path.Combine(_root, "lnk"), Path.Combine(_root, "a", "b"));
        string spelled = _root + "/lnk/../BannedSymbols.txt";

        _ = AssertSyTrustProblem(policy, [Project("App", [spelled], Hashes(spelled, Sha256(Text)))], "did not receive the copy as an AdditionalFiles input");
        Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("App", [path], Hashes(path, Sha256(Text)))]));
    }

    [Fact]
    public void MsBuildMode_AProjectWithoutTheCopy_IsASyTrustProblemToo()
    {
        (InjectPolicy policy, _) = MsBuildPolicyWithCopy();

        _ = AssertSyTrustProblem(policy, [Project("App", [])], "did not receive the copy as an AdditionalFiles input");
    }

    // The swap-and-restore case: the copy's bytes are the validated ones again at scan time, but the compiler read others.
    [Fact]
    public void DotnetMode_ACompileTimeHashThatDiffers_IsASyTrustProblemNamingBothHashes()
    {
        (InjectPolicy policy, string path) = DotnetPolicyWithCopy();
        string swapped = Sha256("// nothing is banned any more\n");

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("App", [path], Hashes(path, swapped))]);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("compiled a different file", problem.Message, StringComparison.Ordinal);
        Assert.Contains(swapped, problem.Message, StringComparison.Ordinal);
        Assert.Contains(Sha256(Text), problem.Message, StringComparison.Ordinal);
    }

    // Fail closed: a dotnet-mode project that carries the copy but no compile-time hash for it is not trusted.
    [Fact]
    public void DotnetMode_AnAbsentCompileTimeHash_IsASyTrustProblem()
    {
        (InjectPolicy policy, string path) = DotnetPolicyWithCopy();

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("App", [path])]);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("has no compile-time hash of the copy", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DotnetMode_AHashUnderAnotherPath_CountsAsAbsent()
    {
        (InjectPolicy policy, string path) = DotnetPolicyWithCopy();

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy,
            [Project("App", [path], Hashes(Path.Combine(_root, "elsewhere.txt"), Sha256(Text)))]);

        Assert.NotNull(problem);
        Assert.Contains("has no compile-time hash of the copy", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DotnetMode_AnUnstableCompileTimeHash_IsASyTrustProblem()
    {
        (InjectPolicy policy, string path) = DotnetPolicyWithCopy();

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("App", [path], Hashes(path, "unstable"))]);

        Assert.NotNull(problem);
        Assert.Equal("SY-TRUST", problem.Id);
        Assert.Contains("unstable", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DotnetMode_EveryFailingProjectIsNamed()
    {
        (InjectPolicy policy, string path) = DotnetPolicyWithCopy();
        CompiledProject missing = Project("App", []);
        CompiledProject unhashed = Project("Lib", [path]);

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [missing, unhashed]);

        Assert.NotNull(problem);
        Assert.Contains(missing.ProjectPath!, problem.Message, StringComparison.Ordinal);
        Assert.Contains(unhashed.ProjectPath!, problem.Message, StringComparison.Ordinal);
    }

    // A scan-time failure wins over the per-project checks.
    [Fact]
    public void AScanTimeMismatch_IsReportedBeforeTheProjects()
    {
        string path = WriteCopy("// changed\n");
        InjectPolicy policy = Policy().WithBannedSymbolsCopy(path, Sha256(Text)) with { RequireCompileTimeHashes = true };

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("App", [])]);

        Assert.NotNull(problem);
        Assert.Contains("was modified after the gate validated it", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MsBuildMode_AReadOnlyCopyWithoutCompileTimeHashes_AddsNoProblem()
    {
        (InjectPolicy policy, string path) = MsBuildPolicyWithCopy();

        Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("App", [path]), Project("Lib", [path])]));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void MsBuildMode_AWritableCopy_IsASyTrustProblem()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the copy's Unix mode is checked on Unix only");
        (InjectPolicy policy, string path) = MsBuildPolicyWithCopy();
        File.SetUnixFileMode(path, ReadOnly | UnixFileMode.UserWrite);

        _ = AssertSyTrustProblem(policy, [Project("App", [path])], "is writable at scan time");
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void MsBuildMode_AWritableCopy_IsASyTrustProblemEvenWithZeroProjects()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the copy's Unix mode is checked on Unix only");
        (InjectPolicy policy, string path) = MsBuildPolicyWithCopy();
        File.SetUnixFileMode(path, ReadOnly | UnixFileMode.OtherWrite);

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, []);

        Assert.NotNull(problem);
        Assert.Contains("is writable at scan time", problem.Message, StringComparison.Ordinal);
    }

    // Dotnet mode decides by the compile-time hash; the copy's mode is not checked.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void DotnetMode_AWritableCopy_IsJudgedByTheCompileTimeHash()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the copy's Unix mode is checked on Unix only");
        (InjectPolicy policy, string path) = DotnetPolicyWithCopy();
        File.SetUnixFileMode(path, ReadOnly | UnixFileMode.UserWrite);

        Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("App", [path], Hashes(path, Sha256(Text)))]));
    }

    // A copy path without a recorded hash skips the scan-time re-read; every project must still carry the copy.
    [Fact]
    public void ACopyPathWithoutARecordedHash_StillRequiresTheCopyInEveryProject()
    {
        string path = WriteCopy(Text);
        InjectPolicy policy = Policy() with { BannedSymbolsCopyPath = path, RequireCompileTimeHashes = false };

        Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("App", [path])]));
        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("Lib", [])]);
        Assert.NotNull(problem);
        Assert.Contains("did not receive the copy as an AdditionalFiles input", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AProjectWithoutAPath_IsNamedByItsProjectName()
    {
        (InjectPolicy policy, _) = DotnetPolicyWithCopy();
        CompiledProject project = new("Nameless", "net10.0", Path.Combine(_root, "Nameless.sarif"));

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [project]);

        Assert.NotNull(problem);
        Assert.Contains("Nameless (net10.0): did not receive the copy", problem.Message, StringComparison.Ordinal);
    }

    // The AdditionalFiles entry is matched by its real path, and the compile-time hash is looked up under the entry as listed.
    [Fact]
    public void DotnetMode_AnAdditionalFilesEntryBehindASymlink_IsTheCopyAndItsHashIsLookedUpUnderTheEntry()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlinks need privileges on Windows");
        (InjectPolicy policy, string path) = DotnetPolicyWithCopy();
        string link = Path.Combine(_root, "linked-rules.txt");
        _ = File.CreateSymbolicLink(link, path);

        Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("App", [link], Hashes(link, Sha256(Text)))]));
        ToolProblem? underTheRealPath = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("App", [link], Hashes(path, Sha256(Text)))]);
        Assert.NotNull(underTheRealPath);
        Assert.Contains("has no compile-time hash of the copy", underTheRealPath.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(UnixFileMode.UserWrite)]
    [InlineData(UnixFileMode.GroupWrite)]
    [InlineData(UnixFileMode.OtherWrite)]
    [UnsupportedOSPlatform("windows")]
    public void MsBuildMode_AnyWriteBit_IsASyTrustProblemNamingTheMode(UnixFileMode writeBit)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the copy's Unix mode is checked on Unix only");
        (InjectPolicy policy, string path) = MsBuildPolicyWithCopy();
        File.SetUnixFileMode(path, ReadOnly | writeBit);

        _ = AssertSyTrustProblem(policy, [Project("App", [path])], $"is writable at scan time (mode {ReadOnly | writeBit})");
    }

    // #1339: the copy's mode cannot be read after the scan-time hash passed. The scan reads each file's hash once (the per-scan
    // cache on InjectPolicy), so the copy read here first and removed afterwards stands for one that vanished between that read
    // and the mode check: File.GetUnixFileMode throws, the verdict fails closed, and the message says the mode was unreadable
    // rather than calling the copy writable.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void MsBuildMode_ACopyWhoseModeCannotBeRead_IsASyTrustProblemSayingSo()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the copy's Unix mode is checked on Unix only");
        (InjectPolicy policy, string path) = MsBuildPolicyWithCopy();
        Assert.Equal(Sha256(Text), policy.GetObservedHash(PathHelper.ResolveFinal(path)!));
        File.Delete(path);

        ToolProblem problem = AssertSyTrustProblem(policy, [Project("App", [path])], "has a mode that could not be read at scan time");
        Assert.DoesNotContain("is writable", problem.Message, StringComparison.Ordinal);
        Assert.Contains(path, problem.Message, StringComparison.Ordinal);
    }

    // A read-only copy does not excuse a missing project entry in msbuild mode: the mode check passes, the project check decides.
    [Fact]
    public void MsBuildMode_AReadOnlyCopyAndAProjectWithoutIt_IsASyTrustProblemNamingTheProject()
    {
        (InjectPolicy policy, string path) = MsBuildPolicyWithCopy();
        CompiledProject without = Project("Lib", []);

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("App", [path]), without]);

        Assert.NotNull(problem);
        Assert.Contains(without.ProjectPath + " (net10.0): did not receive the copy", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("is writable", problem.Message, StringComparison.Ordinal);
    }

    private const UnixFileMode RenamedInMode = ReadOnly | UnixFileMode.UserWrite;

    private const string RenamedInText = "// nothing is banned any more\n";

    // #1319: replaces the copy the way MSBuild 18.12 WriteLinesToFile does, a temp file next to it renamed over it. The copy's 0444
    // mode does not refuse that (the directory stays writable); the arrange step asserts the rename really took effect.
    [UnsupportedOSPlatform("windows")]
    private static void ReplaceByRename(string path, string text, UnixFileMode mode)
    {
        Assert.Equal(ReadOnly, File.GetUnixFileMode(path));
        string temp = path + ".tmp" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, text);
        File.SetUnixFileMode(temp, mode);

        File.Move(temp, path, overwrite: true);

        Assert.False(File.Exists(temp));
        Assert.Equal(text, File.ReadAllText(path));
        Assert.Equal(mode, File.GetUnixFileMode(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [UnsupportedOSPlatform("windows")]
    public void ACopyReplacedByRenameWithOtherBytes_IsASyTrustProblemSayingItWasModified(bool requireCompileTimeHashes)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a rename over a read-only file is Unix semantics");
        (InjectPolicy policy, string path) = requireCompileTimeHashes ? DotnetPolicyWithCopy() : MsBuildPolicyWithCopy();
        ReplaceByRename(path, RenamedInText, RenamedInMode);

        ToolProblem problem = AssertSyTrustProblem(policy, [Project("App", [path], Hashes(path, Sha256(Text)))], "was modified after the gate validated it");
        Assert.Contains(Sha256(RenamedInText), problem.Message, StringComparison.Ordinal);
    }

    // The same bytes renamed in pass the hash; in msbuild mode the renamed-in file is new and writable, and the write-bit check catches it.
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void MsBuildMode_ACopyReplacedByRenameWithTheSameBytes_IsASyTrustProblemFromTheWriteBit()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a rename over a read-only file is Unix semantics");
        (InjectPolicy policy, string path) = MsBuildPolicyWithCopy();
        ReplaceByRename(path, Text, RenamedInMode);

        _ = AssertSyTrustProblem(policy, [Project("App", [path])], $"is writable at scan time (mode {RenamedInMode})");
    }

    // Msbuild mode never reads the compile-time hashes, even a wrong one.
    [Fact]
    public void MsBuildMode_AWrongCompileTimeHash_IsIgnored()
    {
        (InjectPolicy policy, string path) = MsBuildPolicyWithCopy();

        Assert.Null(BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [Project("App", [path], Hashes(path, Sha256("other")))]));
    }

    [Fact]
    public void ACopyPathInALinkCycle_IsASyTrustProblemSayingItCouldNotBeResolved()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlinks need privileges on Windows");
        _ = LinkCycle.In(_root);

        ToolProblem problem = SyTrustProblemForCopyAt(Path.Combine(_root, "a", "BannedSymbols.txt"));

        Assert.Contains("could not be resolved", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MsBuildMode_AnAdditionalFilesEntryInALinkCycle_IsNotTheCopy()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "symlinks need privileges on Windows");
        (InjectPolicy policy, _) = MsBuildPolicyWithCopy();
        _ = LinkCycle.In(_root);
        CompiledProject project = Project("App", [Path.Combine(_root, "a", "BannedSymbols.txt")]);

        ToolProblem? problem = BannedSymbolsCopyCheck.VerifyBannedSymbolsCopy(policy, [project]);

        Assert.NotNull(problem);
        Assert.Contains("did not receive the copy as an AdditionalFiles input", problem.Message, StringComparison.Ordinal);
    }
}
