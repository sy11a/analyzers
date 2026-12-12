using Sy11a.Gate;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// Which msbuild.exe <c>build.tool: msbuild</c> runs (R-002): vswhere first, then PATH, both only at MSBuild 17.8 or later,
/// and never off Windows. The process and file-exists probes and the <see cref="MsBuildResolver.SystemProbe"/> (is-Windows,
/// the Program Files roots, PATH lookup) are fakes, so every case runs on every host and touches no process-wide state. A PATH hit
/// must sit under a Program Files root (#467), and the PATH branch returns and version-probes the link-resolved root and exe.
/// </summary>
public sealed class MsBuildResolverTests
{
    private const string VsWhereRelative = @"Microsoft Visual Studio\Installer\vswhere.exe";

    private const string FakeRoot = "fake-root";

    private static string ProgramFiles => Path.Combine(FakeRoot, "pf");

    private static string VsWhere => Path.Combine(ProgramFiles, VsWhereRelative);

    private static string OnPathExe => Path.Combine(ProgramFiles, "on-path", "MSBuild", "Current", "Bin", "MSBuild.exe");

    /// <summary>
    /// The msbuild.exe of an installation: <c>&lt;root&gt;/&lt;install&gt;/MSBuild/Current/Bin/MSBuild.exe</c>.
    /// </summary>
    private static string Installed(string install) => Path.Combine(FakeRoot, install, "MSBuild", "Current", "Bin", "MSBuild.exe");

    private static string RootOf(string install) => Path.Combine(FakeRoot, install, "MSBuild", "Current");

    private static MsBuildResolver.SystemProbe Windows(string? onPath = null) =>
        new(IsWindows: true, ProgramFilesX86: ProgramFiles, PathLookup: _ => onPath) { ProgramFiles = ProgramFiles };

    /// <summary>
    /// The root the PATH branch returns: the <c>Current</c> folder of <paramref name="exe"/> with its links resolved.
    /// </summary>
    private static string ResolvedRootOf(string exe) => ResolvedPath.Of(ExpectedRoot(exe));

    /// <summary>
    /// The msbuild.exe the PATH branch returns and probes: the resolved root plus the <c>Bin[\arch]\MSBuild.exe</c> tail.
    /// </summary>
    private static string ResolvedExeOf(string exe) => Path.Combine(ResolvedRootOf(exe), Path.GetRelativePath(ExpectedRoot(exe), exe));

    private sealed class Probes
    {
        // What each msbuild.exe prints for -version; a path that is not here exits 1.
        public Dictionary<string, string> Versions { get; } = [with(StringComparer.Ordinal)];

        public List<string> VsWhereOutput { get; } = [];

        public HashSet<string> Existing { get; } = [with(StringComparer.Ordinal)];

        // Paths whose probe hits the 2-minute hard timeout (exit -1, TimedOut true).
        public HashSet<string> TimedOut { get; } = [with(StringComparer.Ordinal)];

        // Paths whose probe exits -1 on its own, without a timeout.
        public HashSet<string> ExitsMinusOne { get; } = [with(StringComparer.Ordinal)];

        public List<string> Calls { get; } = [];

        // The argument list of each probed msbuild.exe -version call.
        public List<string[]> VersionArguments { get; } = [];

        public MsBuildResolver.ProcessProbeAsync Process
        {
            get
            {
                return (file, arguments, _, _) =>
                {
                    Calls.Add(file);
                    if (TimedOut.Contains(file))
                    {
                        return Task.FromResult(new MsBuildResolver.ProcessProbeOutcome(-1, string.Empty, "timed out after 2 minutes", TimedOut: true));
                    }

                    if (ExitsMinusOne.Contains(file))
                    {
                        return Task.FromResult(new MsBuildResolver.ProcessProbeOutcome(-1, string.Empty, "killed", TimedOut: false));
                    }

                    if (string.Equals(file, VsWhere, StringComparison.Ordinal))
                    {
                        return Task.FromResult(new MsBuildResolver.ProcessProbeOutcome(0, string.Join('\n', VsWhereOutput), string.Empty));
                    }

                    VersionArguments.Add([.. arguments]);
                    return Task.FromResult(Versions.TryGetValue(file, out string? version)
                        ? new MsBuildResolver.ProcessProbeOutcome(0, version, string.Empty)
                        : new MsBuildResolver.ProcessProbeOutcome(1, string.Empty, "not found"));
                };
            }
        }

        public MsBuildResolver.FileExistsProbe FileExists => path => Existing.Contains(path);

        public void AddVsWhere() => _ = Existing.Add(VsWhere);

        public void AddCandidate(string msBuildExe, string version)
        {
            VsWhereOutput.Add(msBuildExe);
            _ = Existing.Add(msBuildExe);
            Versions[msBuildExe] = version + "\n";
        }

        // PATH names the raw path (it must exist); the version probe is asked about the resolved exe only.
        public void AddOnPath(string version, string? exe = null)
        {
            string path = exe ?? OnPathExe;
            _ = Existing.Add(path);
            Versions[ResolvedExeOf(path)] = version + "\n";
        }
    }

    [Fact]
    public async Task OffWindows_IsRefusedWithUseDotnetAndNothingIsProbedAsync()
    {
        Probes probes = new();
        probes.AddVsWhere();
        probes.AddCandidate(Installed("vs"), "17.9.0");
        MsBuildResolver.SystemProbe linux = new(IsWindows: false, ProgramFilesX86: ProgramFiles, PathLookup: _ => OnPathExe);

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(linux, probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        AssertWorkspaceRefusal(result, "use dotnet");
        Assert.Empty(probes.Calls);
    }

    [Fact]
    public async Task NullProbes_AreRefusedAsync()
    {
        MsBuildResolver.SystemProbe system = Windows();
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await MsBuildResolver.LocateAsync(null!, (_, _, _, _) => throw new InvalidOperationException(), _ => true, TestContext.Current.CancellationToken));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await MsBuildResolver.LocateAsync(system, null!, _ => true, TestContext.Current.CancellationToken));
        _ = await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await MsBuildResolver.LocateAsync(system, (_, _, _, _) => throw new InvalidOperationException(), null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task VsWhere_NewestCandidateAtOrAboveTheFloorWinsAsync()
    {
        Probes probes = new();
        probes.AddVsWhere();
        probes.AddCandidate(Installed("vs-17.8"), "17.8.3+5e36c52e5");
        probes.AddCandidate(Installed("vs-18.0"), "18.0.1+abcdef");
        probes.AddCandidate(Installed("vs-17.7"), "17.7.5+1234567");

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Null(result.Refusal);
        Assert.Equal(Installed("vs-18.0"), result.MsBuildPath);
        Assert.Equal(RootOf("vs-18.0"), result.MsBuildRoot);
    }

    [Theory]
    [InlineData("17.8.0", true)]
    [InlineData("17.8", true)]
    [InlineData("18.0.1", true)]
    [InlineData("17.7.9", false)]
    [InlineData("16.11.2", false)]
    public async Task VsWhere_TheFloorIsMsBuild178Async(string version, bool accepted)
    {
        Probes probes = new();
        probes.AddVsWhere();
        probes.AddCandidate(Installed("vs"), version);

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Equal(accepted, result.Refusal is null);
        Assert.Equal(accepted ? Installed("vs") : null, result.MsBuildPath);
    }

    [Fact]
    public async Task VsWhere_TheRootIsTheParentOfTheBinFolderAsync()
    {
        Probes probes = new();
        probes.AddVsWhere();
        probes.AddCandidate(Installed("vs"), "17.9.0");

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Equal(Path.GetDirectoryName(Path.GetDirectoryName(Installed("vs"))), result.MsBuildRoot);
        Assert.Equal("Current", Path.GetFileName(result.MsBuildRoot));
    }

    [Fact]
    public async Task VsWhereMissing_FallsBackToMsBuildOnPathAsync()
    {
        Probes probes = new();
        probes.AddOnPath("17.12.6+db18e5cdc");

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(OnPathExe), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Null(result.Refusal);
        Assert.Equal(ResolvedExeOf(OnPathExe), result.MsBuildPath);
        Assert.Equal(ResolvedRootOf(OnPathExe), result.MsBuildRoot);
        Assert.DoesNotContain(VsWhere, probes.Calls, StringComparer.Ordinal);
    }

    [Fact]
    public async Task NoProgramFilesFolder_SkipsVsWhereAndUsesPathAsync()
    {
        Probes probes = new();
        probes.AddVsWhere();
        probes.AddCandidate(Installed("vs"), "17.9.0");
        probes.AddOnPath("17.9.0");
        MsBuildResolver.SystemProbe system = new(IsWindows: true, ProgramFilesX86: null, PathLookup: _ => OnPathExe) { ProgramFiles = ProgramFiles };

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(system, probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Equal(ResolvedExeOf(OnPathExe), result.MsBuildPath);
        Assert.DoesNotContain(VsWhere, probes.Calls, StringComparer.Ordinal);
    }

    [Fact]
    public async Task VsWhereIsTriedBeforePathAsync()
    {
        Probes probes = new();
        probes.AddVsWhere();
        probes.AddCandidate(Installed("vs"), "17.9.0");
        probes.AddOnPath("18.0.0");

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(OnPathExe), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Equal(Installed("vs"), result.MsBuildPath);
        Assert.DoesNotContain(ResolvedExeOf(OnPathExe), probes.Calls, StringComparer.Ordinal);
    }

    [Fact]
    public async Task PathLookupReceivesTheMsBuildFileNameAsync()
    {
        Probes probes = new();
        List<string> asked = [];
        MsBuildResolver.SystemProbe system = new(IsWindows: true, ProgramFilesX86: ProgramFiles, PathLookup: name =>
        {
            asked.Add(name);
            return null;
        });

        _ = await MsBuildResolver.LocateAsync(system, probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Equal(["msbuild.exe"], asked);
    }

    [Fact]
    public async Task VsWhereWithNoUsableCandidate_FallsBackToMsBuildOnPathAsync()
    {
        Probes probes = new();
        probes.AddVsWhere();
        probes.AddCandidate(Installed("vs-old"), "17.7.5");
        probes.AddOnPath("17.9.0");

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(OnPathExe), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Null(result.Refusal);
        Assert.Equal(ResolvedExeOf(OnPathExe), result.MsBuildPath);
    }

    [Fact]
    public async Task MsBuildOnPathBelowTheFloor_IsRefusedAsync()
    {
        Probes probes = new();
        probes.AddOnPath("17.7.0");

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(OnPathExe), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Null(result.MsBuildPath);
        Assert.NotNull(result.Refusal);
    }

    [Fact]
    public async Task NeitherVsWhereNorPath_IsRefusedNamingWhatWasTriedAsync()
    {
        Probes probes = new();

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Null(result.MsBuildPath);
        Assert.Null(result.MsBuildRoot);
        Assert.NotNull(result.Refusal);
        Assert.Equal("SY-WORKSPACE", result.Refusal.Id);
        Assert.Contains("vswhere.exe", result.Refusal.Message, StringComparison.Ordinal);
        Assert.Contains("PATH", result.Refusal.Message, StringComparison.Ordinal);
        Assert.Contains("17.8", result.Refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("")]
    [InlineData("   \n")]
    [InlineData("v17.9.0")]
    public async Task UnparsableVersionOutput_IsRejectedAsync(string output)
    {
        Probes probes = new();
        probes.AddVsWhere();
        probes.AddCandidate(Installed("vs"), "17.9.0");
        probes.Versions[Installed("vs")] = output;

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Null(result.MsBuildPath);
        Assert.NotNull(result.Refusal);
    }

    [Fact]
    public async Task VersionProbe_PassesNoAutoResponseAsync()
    {
        Probes probes = new();
        probes.AddOnPath("17.9.0");

        _ = await MsBuildResolver.LocateAsync(Windows(OnPathExe), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        string[] arguments = Assert.Single(probes.VersionArguments);
        Assert.Equal(["-version", "-nologo", "-noAutoResponse"], arguments);
    }

    private const string TimedOutSuffix = "; a candidate timed out after 2 minutes";

    // One arrange step per named scenario: which candidate hangs (or dies with -1), and whether a later candidate works.
    // A scenario with an expected path ends in success; the others end in a refusal.
    private sealed record ScenarioSpec(Action<Probes> Arrange, string? PathExe = null, Func<string>? Expected = null);

    private static readonly Dictionary<string, ScenarioSpec> _scenarios = new(StringComparer.Ordinal)
    {
        ["version-hangs"] = new(probes => Hang(probes, Installed("vs"))),
        ["vswhere-hangs"] = new(probes =>
        {
            probes.AddVsWhere();
            _ = probes.TimedOut.Add(VsWhere);
        }),
        ["on-path-hangs"] = new(probes =>
        {
            probes.AddOnPath("17.9.0");
            _ = probes.TimedOut.Add(ResolvedExeOf(OnPathExe));
        }, OnPathExe),
        ["version-dies"] = new(probes =>
        {
            probes.AddVsWhere();
            probes.AddCandidate(Installed("vs"), "17.9.0");
            _ = probes.ExitsMinusOne.Add(Installed("vs"));
        }),
        ["none"] = new(_ => { }),
        ["hung-then-working"] = new(probes =>
        {
            Hang(probes, Installed("vs-hung"));
            probes.AddCandidate(Installed("vs-ok"), "17.9.0");
        }, Expected: () => Installed("vs-ok")),
        ["vswhere-hangs-then-path"] = new(probes =>
        {
            probes.AddVsWhere();
            _ = probes.TimedOut.Add(VsWhere);
            probes.AddOnPath("17.9.0");
        }, OnPathExe, () => ResolvedExeOf(OnPathExe)),
    };

    private static void Hang(Probes probes, string exe)
    {
        probes.AddVsWhere();
        probes.AddCandidate(exe, "18.0.0");
        _ = probes.TimedOut.Add(exe);
    }

    private static (MsBuildResolver.SystemProbe System, Probes Probes, string? Expected) Scenario(string name)
    {
        ScenarioSpec spec = _scenarios[name];
        Probes probes = new();
        spec.Arrange(probes);
        return (Windows(spec.PathExe), probes, spec.Expected?.Invoke());
    }

    public static TheoryData<string> RecoveredScenarios => ["hung-then-working", "vswhere-hangs-then-path"];

    [Theory]
    [InlineData("version-hangs", true)]
    [InlineData("vswhere-hangs", true)]
    [InlineData("on-path-hangs", true)]
    [InlineData("version-dies", false)]
    [InlineData("none", false)]
    public async Task ARefusal_NamesATimeoutOnlyWhenACandidateTimedOutAsync(string name, bool namesTimeout)
    {
        (MsBuildResolver.SystemProbe system, Probes probes, _) = Scenario(name);

        ToolProblem refusal = await RefusalOfAsync(system, probes);

        Assert.Equal(namesTimeout, refusal.Message.Contains(TimedOutSuffix + "; tried ", StringComparison.Ordinal));
        Assert.Equal(namesTimeout, refusal.Message.Contains("timed out", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(RecoveredScenarios))]
    public async Task ATimedOutCandidateFollowedByAWorkingOne_IsNotRefusedAsync(string name)
    {
        (MsBuildResolver.SystemProbe system, Probes probes, string? expected) = Scenario(name);

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(system, probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Null(result.Refusal);
        Assert.Equal(expected, result.MsBuildPath);
    }

    private static async Task<ToolProblem> RefusalOfAsync(MsBuildResolver.SystemProbe system, Probes probes)
    {
        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(system, probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Null(result.MsBuildPath);
        Assert.NotNull(result.Refusal);
        Assert.Equal("SY-WORKSPACE", result.Refusal.Id);
        return result.Refusal;
    }

    // The Visual Studio layout: ...\MSBuild\Current\Bin[\amd64|\arm64]\MSBuild.exe, root = Current. Names compare case-insensitively.
    public static TheoryData<string> AcceptedLayouts
    {
        get
        {
            return
            [
                "vs/MSBuild/Current/Bin/MSBuild.exe",
                "vs/MSBuild/Current/Bin/amd64/MSBuild.exe",
                "vs/MSBuild/Current/Bin/arm64/MSBuild.exe",
                "vs/msbuild/current/bin/msbuild.exe",
                "vs/MSBUILD/CURRENT/BIN/AMD64/MSBuild.exe",
                "vs/MSBuild/Current/Bin/ARM64/MSBuild.exe",
            ];
        }
    }

    public static TheoryData<string> RefusedLayouts
    {
        get
        {
            return
            [
                "tools/msbuild.exe",
                "tools/Bin/msbuild.exe",
                "vs/MSBuild/Current/msbuild.exe",
                "vs/MSBuild/15.0/Bin/MSBuild.exe",
                "vs/Current/Bin/MSBuild.exe",
                "vs/Tools/Current/Bin/MSBuild.exe",
                "vs/MSBuild/Current/Bin/x86/MSBuild.exe",
                "vs/MSBuild/Current/Bin/amd64/extra/MSBuild.exe",
            ];
        }
    }

    private static string Layout(string relative) => Path.Combine(ProgramFiles, relative.Replace('/', Path.DirectorySeparatorChar));

    private static string ExpectedRoot(string exe)
    {
        string? folder = Path.GetDirectoryName(exe);
        string name = Path.GetFileName(folder)!;
        string bin = name.Equals("amd64", StringComparison.OrdinalIgnoreCase) || name.Equals("arm64", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(folder)!
            : folder!;
        return Path.GetDirectoryName(bin)!;
    }

    [Theory]
    [MemberData(nameof(AcceptedLayouts))]
    public async Task VsWhere_TheVisualStudioLayoutsGiveTheCurrentFolderAsTheRootAsync(string relative)
    {
        string exe = Layout(relative);
        Probes probes = new();
        probes.AddVsWhere();
        probes.AddCandidate(exe, "17.9.0");

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Null(result.Refusal);
        Assert.Equal(exe, result.MsBuildPath);
        Assert.Equal(ExpectedRoot(exe), result.MsBuildRoot);
        Assert.Equal("current", Path.GetFileName(result.MsBuildRoot), ignoreCase: true);
    }

    [Theory]
    [MemberData(nameof(AcceptedLayouts))]
    public async Task Path_TheVisualStudioLayoutsGiveTheCurrentFolderAsTheRootAsync(string relative)
    {
        string exe = Layout(relative);
        Probes probes = new();
        probes.AddOnPath("17.9.0", exe);

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(exe), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        Assert.Null(result.Refusal);
        Assert.Equal(ResolvedExeOf(exe), result.MsBuildPath);
        Assert.Equal(ResolvedRootOf(exe), result.MsBuildRoot);
    }

    [Theory]
    [MemberData(nameof(RefusedLayouts))]
    public async Task VsWhere_AnyOtherLayoutIsRefusedWithAWorkspaceProblemAsync(string relative)
    {
        string exe = Layout(relative);
        Probes probes = new();
        probes.AddVsWhere();
        probes.AddCandidate(exe, "17.9.0");

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        AssertLayoutRefusal(result, exe);
    }

    [Theory]
    [MemberData(nameof(RefusedLayouts))]
    public async Task Path_AnyOtherLayoutIsRefusedWithAWorkspaceProblemAsync(string relative)
    {
        string exe = Layout(relative);
        Probes probes = new();
        probes.AddOnPath("17.9.0", exe);

        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(Windows(exe), probes.Process, probes.FileExists, TestContext.Current.CancellationToken);

        AssertLayoutRefusal(result, exe);
    }

    private static void AssertLayoutRefusal(MsBuildResolver.Result result, string exe)
    {
        AssertWorkspaceRefusal(result, exe);
        Assert.Contains("MSBuild", result.Refusal!.Message, StringComparison.Ordinal);
        Assert.Contains("Current", result.Refusal.Message, StringComparison.Ordinal);
    }

    // A path that could not be a MSBuild layout never reaches a version probe as the root of anything: ComputeResultOrRefusal is the one gate.
    [Theory]
    [InlineData("msbuild.exe")]
    [InlineData("")]
    public void ComputeResultOrRefusal_AFileNameWithNoFolderIsRefused(string exe)
    {
        MsBuildResolver.Result result = MsBuildResolver.ComputeResultOrRefusal(exe);

        Assert.Null(result.MsBuildRoot);
        Assert.NotNull(result.Refusal);
        Assert.Equal("SY-WORKSPACE", result.Refusal.Id);
    }

    // Makes `linkPath` a link to `target` and names the msbuild.exe that PATH finds through it.
    private static string LinkedMsBuildExe(string linkPath, string target) =>
        Path.Combine(LinkedTree.Link(linkPath, target), "Current", "Bin", "MSBuild.exe");

    private static void AssertWorkspaceRefusal(MsBuildResolver.Result result, string messagePart)
    {
        ToolProblem? refusal = result.Refusal;
        Assert.NotNull(refusal);
        Assert.Equal("SY-WORKSPACE", refusal.Id);
        Assert.Contains(messagePart, refusal.Message, StringComparison.Ordinal);
        Assert.Null(result.MsBuildPath);
        Assert.Null(result.MsBuildRoot);
    }

    private static async Task<(MsBuildResolver.Result Result, List<string> Probed)> LocateOnPathAsync(LinkedTree tree, string onPath)
    {
        List<string> probed = [];
        MsBuildResolver.Result result = await MsBuildResolver.LocateAsync(
            tree.System(onPath), RecordingProbe(probed), path => File.Exists(path), TestContext.Current.CancellationToken);
        return (result, probed);
    }

    // A PATH hit reached through a directory link: the Program Files check, the returned root and exe, and the version probe all use
    // the link-resolved paths, so the build runs exactly the file the gate vetted. Real links in a temp directory.
    [Fact]
    public async Task Path_ALinkIntoProgramFiles_ReturnsAndProbesTheResolvedRootAndExeAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a directory symlink needs a privilege on Windows.");
        using LinkedTree tree = new();
        string realMsBuild = Directory.CreateDirectory(Path.Combine(tree.ProgramFiles, "vs", "MSBuild", "Current", "Bin")).FullName;
        string realExe = Path.Combine(realMsBuild, "MSBuild.exe");
        await File.WriteAllTextAsync(realExe, string.Empty, TestContext.Current.CancellationToken);
        string onPath = LinkedMsBuildExe(Path.Combine(tree.Outside, "MSBuild"), Path.Combine(tree.ProgramFiles, "vs", "MSBuild"));

        (MsBuildResolver.Result result, List<string> probed) = await LocateOnPathAsync(tree, onPath);

        Assert.Null(result.Refusal);
        string resolvedRoot = ResolvedPath.Of(Path.Combine(tree.ProgramFiles, "vs", "MSBuild", "Current"));
        Assert.Equal(resolvedRoot, result.MsBuildRoot);
        Assert.Equal(Path.Combine(resolvedRoot, "Bin", "MSBuild.exe"), result.MsBuildPath);
        Assert.Equal([Path.Combine(resolvedRoot, "Bin", "MSBuild.exe")], probed);
        Assert.DoesNotContain(onPath, probed, StringComparer.Ordinal);
    }

    [Fact]
    public async Task Path_AProgramFilesPathThatLinksOutside_IsRefusedAndNeverProbedAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a directory symlink needs a privilege on Windows.");
        using LinkedTree tree = new();
        string realBin = Directory.CreateDirectory(Path.Combine(tree.Outside, "evil", "MSBuild", "Current", "Bin")).FullName;
        await File.WriteAllTextAsync(Path.Combine(realBin, "MSBuild.exe"), string.Empty, TestContext.Current.CancellationToken);
        string onPath = LinkedMsBuildExe(Path.Combine(tree.ProgramFiles, "vs", "MSBuild"), Path.Combine(tree.Outside, "evil", "MSBuild"));

        (MsBuildResolver.Result result, List<string> probed) = await LocateOnPathAsync(tree, onPath);

        AssertWorkspaceRefusal(result, "must be under Program Files");
        Assert.Contains(onPath, result.Refusal!.Message, StringComparison.Ordinal);
        Assert.Empty(probed);
    }

    private static MsBuildResolver.ProcessProbeAsync RecordingProbe(List<string> probed)
    {
        return (file, _, _, _) =>
        {
            probed.Add(file);
            return Task.FromResult(new MsBuildResolver.ProcessProbeOutcome(0, "17.9.0\n", string.Empty));
        };
    }

    /// <summary>
    /// A temp directory with a Program Files root and an outside folder; links made here are removed with it.
    /// </summary>
    private sealed class LinkedTree : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), "sy11a-msbuild-link-" + Guid.NewGuid().ToString("N"));

        public LinkedTree()
        {
            ProgramFiles = Directory.CreateDirectory(Path.Combine(_path, "pf")).FullName;
            Outside = Directory.CreateDirectory(Path.Combine(_path, "outside")).FullName;
        }

        public string ProgramFiles { get; }

        public string Outside { get; }

        // vswhere is skipped (no x86 root); the trust root is the link-resolved Program Files folder.
        public MsBuildResolver.SystemProbe System(string onPath) =>
            new(IsWindows: true, ProgramFilesX86: null, PathLookup: _ => onPath) { ProgramFiles = PathHelper.ResolveFinal(ProgramFiles) };

        public static string Link(string link, string target)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            _ = Directory.CreateSymbolicLink(link, target);
            return link;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
