using System.IO.Compression;
using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.Affected;
using Sy11a.Gate.GitProcess;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// Every child `dotnet` gets its arguments as a list: a path with a double quote, a space or a leading '-' reaches the process as
/// exactly one argument. The fake dotnet records its argv, one argument per line. The fake is a shell script, so the class is for Unix hosts.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class DotnetArgumentListTests : IDisposable
{
    // A directory name with a double quote and a space, below a segment that starts with '-'.
    private const string Nasty = "-rf \"q\" x";

    private readonly string _scratch = Directory.CreateTempSubdirectory("sy11a-argv-").FullName;
    private readonly TestRepo _repo = new() { Catalog = TestRepo.CatalogOf(("CA1822", "error")) };

    public void Dispose()
    {
        _repo.Dispose();
        Directory.Delete(_scratch, recursive: true);
    }

    private string Log => Path.Combine(_scratch, "argv.log");

    private string Marker => Path.Combine(_scratch, "marker");

    private string FakeDotnet() =>
        FakeDotnets.Install(_scratch, "for a in \"$@\"; do printf '%s\\n' \"$a\"; done >> \"${0%/*}/argv.log\"\necho ran >> \"${0%/*}/marker\"\nexit 0");

    private async Task<string[]> RecordAsync(Func<Task> run)
    {
        try
        {
            await run();
        }
        catch (AffectedException)
        {
            // The graph reader finds no *.ref.txt files after a fake dotnet; the argv is what matters.
        }

        return File.Exists(Log) ? await File.ReadAllLinesAsync(Log, TestContext.Current.CancellationToken) : [];
    }

    [Fact]
    public async Task TrustRootsRunDotnet_PassesEachArgumentAsExactlyOneArgumentAsync()
    {
        string dotnet = FakeDotnet();
        string[] args = ["--info", Path.Combine(_scratch, Nasty, "p.csproj"), "-x --y", "a\"b", "--", "-"];

        string[] recorded = await RecordAsync(async () => _ = await TrustRoots.RunDotnetAsync(_scratch, unsetEnv: null, dotnet, TestContext.Current.CancellationToken, args));

        Assert.Equal(args, recorded);
    }

    [Fact]
    public async Task BuildRunner_PassesTheTargetAndEachPropertyAsOneArgumentAsync()
    {
        string dotnet = FakeDotnet();
        string target = Path.Combine(_scratch, Nasty, "App.csproj");
        string runDir = Path.Combine(_scratch, Nasty, "run");
        string targets = Path.Combine(_scratch, Nasty, "lint.targets");

        string[] recorded = await RecordAsync(async () =>
            _ = await BuildRunner.RunAsync(BuildTool.Dotnet, target, runDir, targets, _scratch, dotnet, buildProperties: null, injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal("build", recorded[0]);
        Assert.Equal(target, recorded[1]);
        Assert.Contains("-p:CustomAfterDirectoryBuildTargets=" + targets, recorded, StringComparer.Ordinal);
        Assert.Contains("-p:CustomAfterMicrosoftCommonCrossTargetingTargets=" + targets, recorded, StringComparer.Ordinal);
        Assert.Contains("-p:Sy11aLintRunDir=" + runDir, recorded, StringComparer.Ordinal);
        // The logger and its record path are one argument; BuildRunner passes -nodeReuse:false itself, so BuildProcess adds no second one.
        string logger = Assert.Single(recorded, a => a.StartsWith("-logger:", StringComparison.Ordinal));
        // Issue #478: the live dotnet build asks the logger to hash the Csc inputs; the flag follows the record path.
        Assert.EndsWith(";" + Path.Combine(runDir, "build-evidence.json") + ";hashInputs", logger, StringComparison.Ordinal);
        Assert.Contains("Sy11a.Gate.BuildLogger.Sy11aBuildLogger,", logger, StringComparison.Ordinal);
        _ = Assert.Single(recorded, a => a.StartsWith("-nodeReuse:", StringComparison.Ordinal));
        Assert.Equal(11, recorded.Length);
    }

    // #482: only a sandboxed dotnet build asks the logger to record skipped imports; the flag follows hashInputs.
    [Fact]
    public async Task BuildRunner_Dotnet_Unsandboxed_LoggerHasHashInputsButNoSkippedImportsAsync()
    {
        string dotnet = FakeDotnet();

        string[] recorded = await RecordAsync(async () =>
            _ = await BuildRunner.RunAsync(BuildTool.Dotnet, "App.csproj", Path.Combine(_scratch, "run"), Path.Combine(_scratch, "t.targets"), _scratch, dotnet, buildProperties: null, injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken));

        string logger = Assert.Single(recorded, a => a.StartsWith("-logger:", StringComparison.Ordinal));
        Assert.EndsWith(";hashInputs", logger, StringComparison.Ordinal);
        Assert.DoesNotContain("skippedImports", logger, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildRunner_Dotnet_Sandboxed_LoggerEndsWithHashInputsAndSkippedImportsAsync()
    {
        string logger = await SandboxedLoggerArgumentAsync(closedRoots: null);

        Assert.EndsWith(";" + Path.Combine(_scratch, "run", "build-evidence.json") + ";hashInputs;skippedImports", logger, StringComparison.Ordinal);
    }

    // #1473 (PR #1484 review minor 4): a sandbox with a closed root hands it to the logger after skippedImports, as one
    // `closedMount=<base64 of the UTF-8 path>` part - inside the sandbox the logger cannot learn it.
    [Fact]
    public async Task BuildRunner_Dotnet_SandboxedWithAClosedRoot_LoggerHandsTheClosedRootOverAsync()
    {
        string closed = Directory.CreateDirectory(Path.Combine(_scratch, "closed")).FullName;

        string logger = await SandboxedLoggerArgumentAsync([closed]);

        Assert.EndsWith(";hashInputs;skippedImports;closedMount=" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(closed)), logger, StringComparison.Ordinal);
    }

    // The -logger: argument of a dotnet build the BuildRunner runs in a real bwrap (the scratch folder writable, `closedRoots`
    // closed); skips where bwrap is not usable.
    private async Task<string> SandboxedLoggerArgumentAsync(IReadOnlyList<string>? closedRoots)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        string? bubblewrap = BuildSandboxProbe.ResolveBubblewrap(_scratch).Path;
        Assert.SkipUnless(bubblewrap is not null && await BuildSandboxProbe.IsAvailableAsync(bubblewrap, BuildSandboxProbe.ProbeTimeout, ct), "bwrap is not usable on this host");
        string dotnet = FakeDotnet();
        BuildSandbox sandbox = new([], [_scratch], bubblewrap, ClosedRoots: closedRoots);

        string[] recorded = await RecordAsync(async () =>
            _ = await BuildRunner.RunAsync(BuildTool.Dotnet, "App.csproj", Path.Combine(_scratch, "run"), Path.Combine(_scratch, "t.targets"), _scratch, dotnet, buildProperties: null, injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: sandbox, cancellationToken: ct));

        return Assert.Single(recorded, a => a.StartsWith("-logger:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BuildRunner_PassesATargetStartingWithADashAsAnAbsolutePathAsync()
    {
        string dotnet = FakeDotnet();
        string[] recorded = await RecordAsync(async () =>
            _ = await BuildRunner.RunAsync(BuildTool.Dotnet, "-nologo", Path.Combine(_scratch, "run"), Path.Combine(_scratch, "t.targets"), _scratch, dotnet, buildProperties: null, injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(Path.GetFullPath("-nologo"), recorded[1]);
        Assert.True(Path.IsPathRooted(recorded[1]));
    }

    // 0006 step 2: the 0001 --full / --changed command line is untouched; the inject switch exists only when profile mode asks for it.
    [Fact]
    public async Task BuildRunner_WithoutAnInjectFile_PassesExactlyTheFullModeArgumentListAsync()
    {
        string dotnet = FakeDotnet();
        string target = Path.Combine(_scratch, "App.csproj");
        string runDir = Path.Combine(_scratch, "run");
        string targets = Path.Combine(_scratch, "lint.targets");

        string[] recorded = await RecordAsync(async () =>
            _ = await BuildRunner.RunAsync(BuildTool.Dotnet, target, runDir, targets, _scratch, dotnet, buildProperties: null, injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(11, recorded.Length);
        Assert.Equal(["build", target, "--no-incremental", "--no-restore", "-nologo", "-noAutoResponse", "-nodeReuse:false"], recorded[..7]);
        Assert.StartsWith("-logger:Sy11a.Gate.BuildLogger.Sy11aBuildLogger,", recorded[7], StringComparison.Ordinal);
        Assert.Equal(
            [
                "-p:CustomAfterDirectoryBuildTargets=" + targets,
                "-p:CustomAfterMicrosoftCommonCrossTargetingTargets=" + targets,
                "-p:Sy11aLintRunDir=" + runDir,
            ],
            recorded[8..]);
        Assert.DoesNotContain(recorded, a => a.Contains("Sy11aInject", StringComparison.Ordinal));
    }

    // The census (R-030) builds through the profile path (user properties + inject file): an up-to-date project would skip Csc and
    // be missing from the counts, so --no-incremental stays right after the target.
    [Fact]
    public async Task BuildRunner_ProfileModeArguments_StillStartWithNoIncrementalAsync()
    {
        string dotnet = FakeDotnet();
        string target = Path.Combine(_scratch, "Profile.slnx");
        string inject = Path.Combine(_scratch, "sy11a.inject.props");
        Dictionary<string, string> properties = new(StringComparer.Ordinal) { ["Configuration"] = "Release" };

        string[] recorded = await RecordAsync(async () =>
            _ = await BuildRunner.RunAsync(BuildTool.Dotnet, target, Path.Combine(_scratch, "run"), Path.Combine(_scratch, "t.targets"), _scratch, dotnet, buildProperties: properties, injectFile: inject, profileGlobalConfig: null, msBuildPath: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(["build", target, "--no-incremental"], recorded[..3]);
        _ = Assert.Single(recorded, a => a is "--no-incremental");
    }

    [Fact]
    public async Task BuildRunner_WithAnInjectFile_PassesItAsTheLastArgumentAsync()
    {
        string dotnet = FakeDotnet();
        string inject = Path.Combine(_scratch, Nasty, "sy11a.inject.props");
        Dictionary<string, string> properties = new(StringComparer.Ordinal) { ["Configuration"] = "Release" };

        string[] recorded = await RecordAsync(async () =>
            _ = await BuildRunner.RunAsync(BuildTool.Dotnet, "App.csproj", Path.Combine(_scratch, "run"), Path.Combine(_scratch, "t.targets"), _scratch, dotnet, buildProperties: properties, injectFile: inject, profileGlobalConfig: null, msBuildPath: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal("-p:Sy11aInjectProfileGlobalConfig=", recorded[^1]);
        Assert.Equal("-p:Sy11aInjectFile=" + inject, recorded[^2]);
        Assert.Equal(14, recorded.Length);
        _ = Assert.Single(recorded, a => a.StartsWith("-p:Sy11aInjectFile=", StringComparison.Ordinal));
        Assert.True(Array.IndexOf(recorded, "-p:Sy11aLintRunDir=" + Path.Combine(_scratch, "run")) < recorded.Length - 2, "the lint's own switches come before the inject switch");
    }

    [Fact]
    public async Task BuildRunner_PutsUserPropertiesBeforeTheLintsOwnAndEscapesTheirValuesAsync()
    {
        string dotnet = FakeDotnet();
        string targets = Path.Combine(_scratch, "lint.targets");
        Dictionary<string, string> properties = new(StringComparer.Ordinal) { ["Version"] = "a;b,c%d", ["Configuration"] = "Release" };

        string[] recorded = await RecordAsync(async () =>
            _ = await BuildRunner.RunAsync(BuildTool.Dotnet, "App.csproj", Path.Combine(_scratch, "run"), targets, _scratch, dotnet, buildProperties: properties, injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken));

        int configuration = Array.IndexOf(recorded, "-p:Configuration=Release");
        int version = Array.IndexOf(recorded, "-p:Version=a%3Bb%2Cc%25d");
        Assert.True(configuration >= 0, "the Configuration switch is passed");
        Assert.True(version >= 0, "the escaped Version switch is passed");
        int[] lint =
        [
            Array.IndexOf(recorded, "-p:CustomAfterDirectoryBuildTargets=" + targets),
            Array.IndexOf(recorded, "-p:CustomAfterMicrosoftCommonCrossTargetingTargets=" + targets),
            Array.IndexOf(recorded, "-p:Sy11aLintRunDir=" + Path.Combine(_scratch, "run")),
        ];
        Assert.DoesNotContain(-1, lint);
        Assert.All(lint, index => Assert.True(index > Math.Max(configuration, version), "the lint's -p: switches come after every user -p: switch"));
    }

    // 0006 step 2, R-002: build.tool msbuild runs msbuild.exe directly. The fake dotnet stands in for the msbuild.exe path.
    private async Task<(string[] Recorded, BuildResult? Result)> RecordMsBuildAsync(
        string target,
        string runDir,
        string targets,
        IReadOnlyDictionary<string, string>? properties,
        string? inject)
    {
        string msBuild = FakeDotnet();
        BuildResult? result = null;
        string[] recorded = await RecordAsync(async () =>
            result = await BuildRunner.RunAsync(BuildTool.MsBuild, target, runDir, targets, _scratch, "unused-dotnet", buildProperties: properties, injectFile: inject, profileGlobalConfig: null, msBuildPath: msBuild, sandbox: null, cancellationToken: TestContext.Current.CancellationToken));
        return (recorded, result);
    }

    [Fact]
    public async Task BuildRunner_MsBuild_HasNoBuildVerbAndTheTargetComesFirstAsync()
    {
        string target = Path.Combine(_scratch, Nasty, "App.csproj");

        (string[] recorded, _) = await RecordMsBuildAsync(target, Path.Combine(_scratch, "run"), Path.Combine(_scratch, "t.targets"), new Dictionary<string, string>(StringComparer.Ordinal), inject: null);

        Assert.Equal(target, recorded[0]);
        Assert.DoesNotContain("build", recorded, StringComparer.Ordinal);
        Assert.DoesNotContain("--no-incremental", recorded, StringComparer.Ordinal);
    }

    [Fact]
    public async Task BuildRunner_MsBuild_PassesRebuildAndTheBinlogInPlaceOfNoIncrementalAndTheLoggerAsync()
    {
        string target = Path.Combine(_scratch, "App.csproj");
        string runDir = Path.Combine(_scratch, Nasty, "run");
        string targets = Path.Combine(_scratch, "lint.targets");

        (string[] recorded, BuildResult? result) = await RecordMsBuildAsync(target, runDir, targets, new Dictionary<string, string>(StringComparer.Ordinal), inject: null);

        Assert.Equal(10, recorded.Length);
        Assert.Equal([target, "-t:Rebuild", "-restore", "-nologo", "-noAutoResponse", "-nodeReuse:false"], recorded[..6]);
        Assert.StartsWith("-bl:" + runDir + Path.DirectorySeparatorChar + "msbuild-", recorded[6], StringComparison.Ordinal);
        Assert.EndsWith(".binlog", recorded[6], StringComparison.Ordinal);
        Assert.Equal(
            [
                "-p:CustomAfterDirectoryBuildTargets=" + targets,
                "-p:CustomAfterMicrosoftCommonCrossTargetingTargets=" + targets,
                "-p:Sy11aLintRunDir=" + runDir,
            ],
            recorded[7..]);
        Assert.DoesNotContain(recorded, a => a.StartsWith("-logger:", StringComparison.Ordinal));
        // Issue #478: the msbuild branch replays a binlog after the build and never asks for hashing.
        Assert.DoesNotContain(recorded, a => a.Contains("hashInputs", StringComparison.Ordinal));
        Assert.DoesNotContain(recorded, a => a.Contains("skippedImports", StringComparison.Ordinal));
        Assert.NotNull(result);
        Assert.Equal(recorded[6]["-bl:".Length..], result.BinlogPath);
    }

    [Fact]
    public async Task BuildRunner_MsBuild_BinlogNameIsAFreshGuidInTheRunDirectoryAsync()
    {
        string runDir = Path.Combine(_scratch, "run");

        (string[] first, _) = await RecordMsBuildAsync("App.csproj", runDir, Path.Combine(_scratch, "t.targets"), new Dictionary<string, string>(StringComparer.Ordinal), inject: null);
        File.Delete(Log);
        (string[] second, _) = await RecordMsBuildAsync("App.csproj", runDir, Path.Combine(_scratch, "t.targets"), new Dictionary<string, string>(StringComparer.Ordinal), inject: null);

        string name = Path.GetFileNameWithoutExtension(first[6]["-bl:".Length..]);
        Assert.Equal(runDir, Path.GetDirectoryName(first[6]["-bl:".Length..]));
        Assert.StartsWith("msbuild-", name, StringComparison.Ordinal);
        Assert.True(Guid.TryParse(name["msbuild-".Length..], out _), "the name carries a GUID");
        Assert.NotEqual(first[6], second[6], StringComparer.Ordinal);
    }

    [Fact]
    public async Task BuildRunner_MsBuild_PutsUserPropertiesBeforeTheLintsOwnAndTheInjectFileLastAsync()
    {
        string inject = Path.Combine(_scratch, Nasty, "sy11a.inject.props");
        string runDir = Path.Combine(_scratch, "run");
        string targets = Path.Combine(_scratch, "lint.targets");
        Dictionary<string, string> properties = new(StringComparer.Ordinal) { ["Version"] = "a;b", ["Configuration"] = "Release" };

        (string[] recorded, _) = await RecordMsBuildAsync("App.csproj", runDir, targets, properties, inject);

        Assert.Equal(14, recorded.Length);
        Assert.Equal(["-p:Configuration=Release", "-p:Version=a%3Bb"], recorded[7..9]);
        Assert.Equal(
            [
                "-p:CustomAfterDirectoryBuildTargets=" + targets,
                "-p:CustomAfterMicrosoftCommonCrossTargetingTargets=" + targets,
                "-p:Sy11aLintRunDir=" + runDir,
                "-p:Sy11aInjectFile=" + inject,
                "-p:Sy11aInjectProfileGlobalConfig=",
            ],
            recorded[9..]);
    }

    [Fact]
    public async Task BuildRunner_MsBuild_WithoutAnInjectFile_PassesNoInjectSwitchAsync()
    {
        (string[] recorded, _) = await RecordMsBuildAsync("App.csproj", Path.Combine(_scratch, "run"), Path.Combine(_scratch, "t.targets"), new Dictionary<string, string>(StringComparer.Ordinal), inject: null);

        Assert.DoesNotContain(recorded, a => a.Contains("Sy11aInject", StringComparison.Ordinal));
    }

    // BuildRunner.RunAsync takes IReadOnlyDictionary? and every 0001 caller passes null, and the overload that carries the
    // build tool treats null as "no extra properties" too.
    [Fact]
    public async Task BuildRunner_MsBuild_WithNullBuildProperties_StillRunsAsync()
    {
        (string[] recorded, BuildResult? result) = await RecordMsBuildAsync("App.csproj", Path.Combine(_scratch, "run"), Path.Combine(_scratch, "t.targets"), properties: null, inject: null);

        Assert.NotEmpty(recorded);
        Assert.NotNull(result);
    }

    [Fact]
    public async Task BuildRunner_MsBuild_WithoutAnMsBuildPath_IsRefusedAndNothingRunsAsync()
    {
        string dotnet = FakeDotnet();

        _ = await Assert.ThrowsAsync<ArgumentException>(async () =>
            await BuildRunner.RunAsync(BuildTool.MsBuild, "App.csproj", Path.Combine(_scratch, "run"), Path.Combine(_scratch, "t.targets"), _scratch, dotnet, buildProperties: new Dictionary<string, string>(StringComparer.Ordinal), injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken));

        Assert.False(File.Exists(Marker), "no process was started");
    }

    [Fact]
    public async Task BuildRunner_MsBuild_WithASandbox_IsRefusedBeforeAnyProcessStartsAsync()
    {
        string dotnet = FakeDotnet();
        BuildSandbox sandbox = new([], [], "/usr/bin/bwrap");

        BuildSandboxException ex = await Assert.ThrowsAsync<BuildSandboxException>(async () =>
            await BuildRunner.RunAsync(BuildTool.MsBuild, "App.csproj", Path.Combine(_scratch, "run"), Path.Combine(_scratch, "t.targets"), _scratch, dotnet, buildProperties: new Dictionary<string, string>(StringComparer.Ordinal), injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: sandbox, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains("msbuild", ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Marker), "no process was started");
        Assert.False(Directory.Exists(Path.Combine(_scratch, "run")), "the refusal comes before the run directory is made");
    }

    [Fact]
    public async Task BuildRunner_Dotnet_ThroughTheBuildToolOverload_KeepsTheDotnetListAndLeavesNoBinlogAsync()
    {
        string dotnet = FakeDotnet();
        string target = Path.Combine(_scratch, "App.csproj");
        string runDir = Path.Combine(_scratch, "run");
        string targets = Path.Combine(_scratch, "lint.targets");
        BuildResult? result = null;

        string[] recorded = await RecordAsync(async () =>
            result = await BuildRunner.RunAsync(BuildTool.Dotnet, target, runDir, targets, _scratch, dotnet, buildProperties: new Dictionary<string, string>(StringComparer.Ordinal), injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(["build", target, "--no-incremental", "--no-restore", "-nologo", "-noAutoResponse", "-nodeReuse:false"], recorded[..7]);
        Assert.StartsWith("-logger:Sy11a.Gate.BuildLogger.Sy11aBuildLogger,", recorded[7], StringComparison.Ordinal);
        Assert.EndsWith(";" + Path.Combine(runDir, "build-evidence.json") + ";hashInputs", recorded[7], StringComparison.Ordinal);
        Assert.Equal(11, recorded.Length);
        Assert.DoesNotContain(recorded, a => a.StartsWith("-bl:", StringComparison.Ordinal));
        Assert.NotNull(result);
        Assert.Null(result.BinlogPath);
    }

    [Fact]
    public async Task ProjectGraphReader_PassesTheTargetAndEachPropertyAsOneArgumentAsync()
    {
        string dotnet = FakeDotnet();
        string target = Path.Combine(_scratch, Nasty, "App.csproj");
        string runDir = Path.Combine(_scratch, Nasty, "run");
        string targets = Path.Combine(_scratch, Nasty, "lint.targets");

        string[] recorded = await RecordAsync(async () =>
            _ = await ProjectGraphReader.RunAsync(target, runDir, targets, _scratch, dotnet, TestContext.Current.CancellationToken));
        Assert.Equal("msbuild", recorded[0]);
        Assert.Equal(target, recorded[1]);
        Assert.Contains("-p:CustomAfterDirectoryBuildTargets=" + targets, recorded, StringComparer.Ordinal);
        Assert.Contains("-p:CustomAfterMicrosoftCommonCrossTargetingTargets=" + targets, recorded, StringComparer.Ordinal);
        Assert.Contains("-p:Sy11aLintRunDir=" + runDir, recorded, StringComparer.Ordinal);
        Assert.Equal(9, recorded.Length);
    }

    // #1369: the sandboxed graph read is the same read - under the real bwrap, the fake dotnet sees exactly the argument list
    // the host read passes, the nasty path still one argument each.
    [Fact]
    public async Task ProjectGraphReader_Sandboxed_PassesTheSameArgumentListAsTheHostReadAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        SandboxProgramResolution resolution = BuildSandboxProbe.ResolveBubblewrap(_scratch);
        Assert.SkipUnless(resolution is { Refused: null, Path: not null }, "bwrap is not on a trusted PATH entry of this host");
        Assert.SkipUnless(
            await BuildSandboxProbe.IsAvailableAsync(resolution.Path, BuildSandboxProbe.ProbeTimeout, TestContext.Current.CancellationToken),
            "bwrap is missing or user namespaces are blocked on this host");
        string[] host = await RecordAsync(GraphRead(sandbox: null));
        File.Delete(Log);
        File.Delete(Marker);

        string[] sandboxed = await RecordAsync(GraphRead(new BuildSandbox(ReadOnlyPaths: [], WritablePaths: [_scratch], resolution.Path)));

        Assert.True(File.Exists(Marker), "the fake dotnet did not run inside the sandbox");
        Assert.Equal(9, host.Length);
        Assert.Equal(host, sandboxed);
    }

    [Fact]
    public async Task ProjectGraphReader_Sandboxed_RefusesANullSandboxBeforeAnyStartAsync()
    {
        string dotnet = FakeDotnet();
        string runDir = Path.Combine(_scratch, "run");

        ArgumentNullException ex = await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await ProjectGraphReader.RunAsync(Path.Combine(_scratch, "App.csproj"), runDir, Path.Combine(_scratch, "lint.targets"), _scratch, dotnet, sandbox: null!, TestContext.Current.CancellationToken));

        Assert.Equal("sandbox", ex.ParamName);
        Assert.False(File.Exists(Marker), "no process was started");
        Assert.False(Directory.Exists(runDir), "the refusal comes before the run directory is made");
    }

    // #1369: a program the sandboxed path would refuse to start (not fully qualified) is the sandbox's failure, raised before the
    // run directory is made and before any child starts.
    [Theory]
    [InlineData("bwrap", true, "sandbox program")]
    [InlineData("/usr/bin/bwrap", false, "sandboxed dotnet program")]
    public async Task ProjectGraphReader_Sandboxed_ARelativeProgramIsASandboxThatDidNotStartAsync(string bubblewrap, bool fullDotnet, string subject)
    {
        string dotnet = fullDotnet ? FakeDotnet() : "dotnet";
        (string target, string runDir, string targets) = GraphReadPaths;
        BuildSandbox sandbox = new(ReadOnlyPaths: [], WritablePaths: [_scratch], bubblewrap);

        BuildSandboxException ex = await Assert.ThrowsAsync<BuildSandboxException>(async () =>
            await ProjectGraphReader.RunAsync(target, runDir, targets, _scratch, dotnet, sandbox, TestContext.Current.CancellationToken));

        Assert.StartsWith("the build sandbox did not start: ", ex.Message, StringComparison.Ordinal);
        Assert.Contains(subject, ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Marker), "a child started");
        Assert.False(Directory.Exists(runDir), "the refusal comes before the run directory is made");
    }

    // The graph read's target, run directory and targets file, each below the nasty segment.
    private (string Target, string RunDir, string Targets) GraphReadPaths =>
        (Path.Combine(_scratch, Nasty, "App.csproj"), Path.Combine(_scratch, Nasty, "run"), Path.Combine(_scratch, Nasty, "lint.targets"));

    // One graph read through the fake dotnet: the host read for a null sandbox, else the sandboxed overload.
    private Func<Task> GraphRead(BuildSandbox? sandbox)
    {
        string dotnet = FakeDotnet();
        (string target, string runDir, string targets) = GraphReadPaths;
        CancellationToken token = TestContext.Current.CancellationToken;
        return async () => _ = sandbox is null
            ? await ProjectGraphReader.RunAsync(target, runDir, targets, _scratch, dotnet, token)
            : await ProjectGraphReader.RunAsync(target, runDir, targets, _scratch, dotnet, sandbox, token);
    }

    // A package whose nupkg carries a signature entry, so `dotnet nuget verify` actually runs; returns the analyzer dll.
    private async Task<string> InstallSignedLookingPackageAsync(string id)
    {
        string folder = Path.Combine(_repo.PackagesRoot, id, "1.0.0");
        string dll = Path.Combine(folder, "analyzers", "dotnet", "cs", "Some.dll");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
        await File.WriteAllTextAsync(dll, "x", TestContext.Current.CancellationToken);
        await using FileStream stream = new(Path.Combine(folder, $"{id}.1.0.0.nupkg"), FileMode.Create, FileAccess.ReadWrite);
        await using ZipArchive zip = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: null, TestContext.Current.CancellationToken);
        await using Stream entry = await zip.CreateEntry(".signature.p7s").OpenAsync(TestContext.Current.CancellationToken);
        await entry.WriteAsync(new byte[] { 1, 2, 3 }, TestContext.Current.CancellationToken);
        return dll;
    }

    // The repository's projects once App, whose one analyzer is <paramref name="dll"/>, is added.
    private IReadOnlyList<CompiledProject> ProjectsWith(string dll)
    {
        _ = _repo.AddWith("App", "net10.0", p => p with { Analyzers = [dll] });
        return _repo.Projects;
    }

    [Fact]
    public async Task NugetVerify_GetsOneAbsoluteArgumentNamedPackageNupkgInItsOwnDirectoryAsync()
    {
        string dotnet = FakeDotnet();
        string dll = await InstallSignedLookingPackageAsync("some.package");

        string[] recorded = await RecordAsync(async () => _ = await PackageSignatureTrust.EvaluateAsync(
            _repo.Trust, dotnet, ProjectsWith(dll), preTrustedAnalyzers: null, TestContext.Current.CancellationToken));

        // The gate also passes its own absolute `--configfile <path>`, so the nupkg is not the only absolute argument; it is the one named package.nupkg.
        // The shape is closed: `nuget verify --all --configfile <config> <nupkg>`, six arguments, so an extra argument cannot carry the id.
        Assert.Equal(6, recorded.Length);
        Assert.Equal(["nuget", "verify", "--all"], recorded[..3]);
        string nupkg = Assert.Single(recorded, a => string.Equals(Path.GetFileName(a), "package.nupkg", StringComparison.Ordinal));
        Assert.True(Path.IsPathRooted(nupkg));
        Assert.DoesNotContain(recorded, a => a.Contains("some.package", StringComparison.Ordinal));

        // The intent of the config argument: the value after `--configfile` is the gate's own config - absolute, named
        // nuget.config, and standing in the directory of the nupkg it verifies.
        string configFile = AssertConfigFileValue(recorded, nupkg);
        Assert.False(Directory.Exists(Path.GetDirectoryName(nupkg)), "the per-package temp directory is removed");
        Assert.False(File.Exists(configFile), "the gate's config goes with the per-package temp directory");
    }

    // The value after `--configfile`: absolute, named nuget.config (the gate's own file name), and in the directory of the nupkg.
    private static string AssertConfigFileValue(string[] recorded, string nupkg)
    {
        int at = Array.IndexOf(recorded, "--configfile");
        Assert.True(at >= 0 && at + 1 < recorded.Length, "`--configfile` is followed by its value");
        string value = recorded[at + 1];
        Assert.True(Path.IsPathRooted(value), "the --configfile value is absolute");
        Assert.Equal("nuget.config", Path.GetFileName(value));
        Assert.Equal(Path.GetDirectoryName(nupkg), Path.GetDirectoryName(value));
        return value;
    }

    // '-' is inside the plain alphabet, so an id starting with it is not refused; it is harmless because the id never reaches
    // the command line: the verified file is always the absolute package.nupkg copy.
    [Fact]
    public async Task PackageIdStartingWithADash_NeverReachesTheCommandLineAsync()
    {
        string dotnet = FakeDotnet();
        string dll = await InstallSignedLookingPackageAsync("-x");

        string[] recorded = await RecordAsync(async () => _ = await PackageSignatureTrust.EvaluateAsync(
            _repo.Trust, dotnet, ProjectsWith(dll), preTrustedAnalyzers: null, TestContext.Current.CancellationToken));

        string nupkg = Assert.Single(recorded, a => string.Equals(Path.GetFileName(a), "package.nupkg", StringComparison.Ordinal));
        _ = AssertConfigFileValue(recorded, nupkg);
        Assert.DoesNotContain(recorded, a => a.Contains("/-x/", StringComparison.Ordinal));
        Assert.DoesNotContain(recorded, a => string.Equals(a, "-x", StringComparison.Ordinal));
        Assert.DoesNotContain(recorded, a => a.Contains("-x.1.0.0", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("bad\"id")]
    [InlineData("a b")]
    [InlineData("a;b")]
    public async Task PackageIdOutsideThePlainAlphabet_IsRefusedAndNoProcessIsStartedAsync(string id)
    {
        string dotnet = FakeDotnet();
        string dll = await InstallSignedLookingPackageAsync(id);

        PackageSignatureTrust.Cache cache = await PackageSignatureTrust.EvaluateAsync(
            _repo.Trust, dotnet, ProjectsWith(dll), preTrustedAnalyzers: null, TestContext.Current.CancellationToken);

        Assert.False(File.Exists(Marker), "no process was started");
        Assert.False(cache.IsTrustedAnalyzer(dll));
        string described = cache.DescribeUntrusted(dll, "<not evaluated>");
        Assert.Contains("invalid package id", described, StringComparison.Ordinal);
    }
}
