using System.Runtime.Versioning;

namespace Sy11a.Test.EndToEndTests;

/// <summary>
/// `sy11a-test mutate --affected` end to end: how the medium tier starts Stryker.
/// </summary>
[Collection("Mutate")]
public sealed class MutateEndToEndTests : IClassFixture<GateRepoFixture>
{
    private readonly GateRepoFixture _repo;

    public MutateEndToEndTests(GateRepoFixture repo) => _repo = repo;

    // The medium tier has no sandbox: the process is the Stryker executable and its argv is exactly the Stryker
    // arguments. A fake dotnet-stryker, installed where the tool looks for its verified install, records its argv.
    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task Medium_tier_starts_stryker_with_exactly_the_stryker_argumentsAsync()
    {
        await GateToolHarness.RequireDockerAsync();
        await _repo.ResetAsync();

        // Only the medium project is affected, so the run reaches it first (a small project would run before it).
        _repo.Replace("Gate.slnx", "  <Project Path=\"src/Lib.SmallTests/Lib.SmallTests.csproj\" />\n", string.Empty);
        Directory.Delete(_repo.FullPath("src/Lib.SmallTests"), recursive: true);
        await _repo.CommitBaselineAsync();
        _repo.Replace(GateRepoFixture.LibSource, "left + right", "right + left");
        await _repo.CommitChangeAsync();

        string cacheRoot = Path.Combine(_repo.OutputDirectory, "xdg-cache-" + Guid.NewGuid().ToString("N"));
        string argvFile = Path.Combine(cacheRoot, "stryker.argv");
        // The cache root is under the fixture's output directory, which the fixture deletes on dispose.
        await InstallFakeStrykerAsync(cacheRoot, argvFile);

        CheckRun run = await ToolHarness.RunAsync(_repo.Mutate(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["XDG_CACHE_HOME"] = cacheRoot },
            "--affected",
            "--base",
            "origin/master"));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-test: Stryker exited 1 for Lib.MediumTests", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(run.SarifPath), "a mutate.json was written on a tool failure." + Environment.NewLine + run.Describe());
        Assert.True(File.Exists(argvFile), "the fake Stryker was never started." + Environment.NewLine + run.Describe());
        string[] argv = await File.ReadAllLinesAsync(argvFile, TestContext.Current.CancellationToken);
        Assert.True(
            argv is ["--config-file", var configFile, "--output", var outputDirectory, "--skip-version-check"]
                && configFile.EndsWith("stryker-config.json", StringComparison.Ordinal)
                && string.Equals(Path.GetDirectoryName(configFile), Path.GetDirectoryName(outputDirectory), StringComparison.Ordinal),
            "argv was: " + string.Join(" | ", argv) + Environment.NewLine + run.Describe());
    }

    // The exit 2 paths (R-090, R-098). Each ends before the output is written: no `mutate.json`, only a stderr line.

    // Stryker exits non-zero on a small project: the same tool failure as on a medium one, with no Docker involved.
    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task Stryker_exiting_non_zero_on_a_small_project_is_a_tool_failureAsync()
    {
        await PrepareSmallOnlyChangeAsync();
        string cacheRoot = NewCacheRoot();
        await InstallFakeStrykerAsync(cacheRoot, Path.Combine(cacheRoot, "stryker.argv"));

        CheckRun run = await ToolHarness.RunAsync(_repo.Mutate(CacheEnvironment(cacheRoot), "--affected", "--base", "origin/master"));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-test: Stryker exited 1 for Lib.SmallTests", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(run.SarifPath), "a mutate.json was written on a tool failure." + Environment.NewLine + run.Describe());
        Assert.DoesNotContain("## Mutation testing", run.Output, StringComparison.Ordinal);
    }

    // Stryker fails to build inside the sandbox (its /tmp tmpfs hides a packages folder under /tmp): the failure
    // keeps its tool-failure shape and gains a hint about NUGET_PACKAGES. The fake output names a /tmp path itself, so the
    // result does not depend on the caller's TMPDIR (#599).
    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task Stryker_failing_to_find_the_project_on_a_small_project_prints_the_packages_hintAsync()
    {
        await PrepareSmallOnlyChangeAsync();
        string cacheRoot = NewCacheRoot();
        await InstallFakeStrykerAsync(cacheRoot, Path.Combine(cacheRoot, "stryker.argv"), "error: No project found in /tmp/nuget/packages");

        CheckRun run = await ToolHarness.RunAsync(_repo.Mutate(CacheEnvironment(cacheRoot), "--affected", "--base", "origin/master"));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-test: Stryker exited 1 for Lib.SmallTests", run.Error, StringComparison.Ordinal);
        Assert.Contains("sy11a-test: Stryker could not build Lib.SmallTests inside the sandbox", run.Error, StringComparison.Ordinal);
        Assert.Contains("set NUGET_PACKAGES", run.Error, StringComparison.Ordinal);
    }

    // The hint is for the sandboxed small tier only, and only for these build failures.
    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task Stryker_failing_for_another_reason_on_a_small_project_prints_no_packages_hintAsync()
    {
        await PrepareSmallOnlyChangeAsync();
        string cacheRoot = NewCacheRoot();
        await InstallFakeStrykerAsync(cacheRoot, Path.Combine(cacheRoot, "stryker.argv"), "something else broke");

        CheckRun run = await ToolHarness.RunAsync(_repo.Mutate(CacheEnvironment(cacheRoot), "--affected", "--base", "origin/master"));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.DoesNotContain("NUGET_PACKAGES", run.Error, StringComparison.Ordinal);
    }

    // A nupkg in the cache whose hash is not the pinned one: the installer refuses it, nothing is started.
    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task A_nupkg_with_the_wrong_hash_is_a_tool_failureAsync()
    {
        await PrepareSmallOnlyChangeAsync();
        string cacheRoot = NewCacheRoot();
        string versionDirectory = Path.Combine(cacheRoot, "sy11a-test", "stryker", StrykerVersion);
        _ = Directory.CreateDirectory(versionDirectory);
        await File.WriteAllTextAsync(
            Path.Combine(versionDirectory, "dotnet-stryker." + StrykerVersion + ".nupkg"),
            "this is not the pinned package",
            TestContext.Current.CancellationToken);

        CheckRun run = await ToolHarness.RunAsync(_repo.Mutate(CacheEnvironment(cacheRoot), "--affected", "--base", "origin/master"));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-test: could not install Stryker:", run.Error, StringComparison.Ordinal);
        Assert.Contains("but the policy pins", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(run.SarifPath), "a mutate.json was written on a tool failure." + Environment.NewLine + run.Describe());
        Assert.False(Directory.Exists(Path.Combine(versionDirectory, "tool")), "the tool was installed from an unverified package.");
    }

    // No sandbox for a small project (#961): a fake bwrap in a user-writable directory on the PATH is refused by the
    // preflight's ownership check — the fake never runs. The preflight stops the run before Stryker is installed, with
    // the refusal text (the plant's directory and the violated ownership condition) under SYT-PREFLIGHT.
    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task Unavailable_sandbox_for_a_small_project_is_a_tool_failureAsync()
    {
        await PrepareSmallOnlyChangeAsync();
        string fakeBwrap = Path.Combine(_repo.FakeBinDirectory, "bwrap");
        string fakeRan = _repo.NewMarkerPath();
        await File.WriteAllTextAsync(fakeBwrap, "#!/bin/sh\n: > '" + fakeRan + "'\nexit 0\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(fakeBwrap, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string cacheRoot = NewCacheRoot();
        string path = _repo.FakeBinDirectory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        Dictionary<string, string> environment = CacheEnvironment(cacheRoot);
        environment["PATH"] = path;

        CheckRun run = await ToolHarness.RunAsync(_repo.Mutate(environment, "--affected", "--base", "origin/master"));

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("sy11a-test: SYT-PREFLIGHT:", run.Error, StringComparison.Ordinal);
        Assert.Contains(_repo.FakeBinDirectory, run.Error, StringComparison.Ordinal);
        Assert.Contains("not root (uid 0)", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(run.SarifPath), "a mutate.json was written on a tool failure." + Environment.NewLine + run.Describe());
        Assert.False(Directory.Exists(cacheRoot), "Stryker was installed although the sandbox is missing.");
        Assert.False(File.Exists(fakeRan), "the fake bwrap ran although the preflight refused it.");
    }

    // Only the small project is left (no Docker needed), the change is one line of Lib, committed over a baseline.
    private async Task PrepareSmallOnlyChangeAsync()
    {
        await _repo.ResetAsync();
        _repo.RemoveProject("Lib.MediumTests");
        _repo.RemoveProject("Lib.LargeTests");
        await _repo.CommitBaselineAsync();
        _repo.Replace(GateRepoFixture.LibSource, "left + right", "right + left");
        await _repo.CommitChangeAsync();
    }

    // The cache root is under the fixture's output directory, which the fixture deletes on dispose.
    private string NewCacheRoot() => Path.Combine(_repo.OutputDirectory, "xdg-cache-" + Guid.NewGuid().ToString("N"));

    private static Dictionary<string, string> CacheEnvironment(string cacheRoot) =>
        new(StringComparer.Ordinal) { ["XDG_CACHE_HOME"] = cacheRoot };

    // The Stryker version the installer pins; mirrors TestPolicy.StrykerVersion.
    private const string StrykerVersion = "5.0.0";

    // Puts a copy of the real, hash-verified dotnet-stryker nupkg into a cache of its own (the installer accepts an
    // existing install when the nupkg hash matches) and a fake tool next to it.
    [SupportedOSPlatform("linux")]
    private static async Task InstallFakeStrykerAsync(string cacheRoot, string argvFile, string output = "")
    {
        string realCache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } xdg && Path.IsPathRooted(xdg)
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        const string nupkgName = "dotnet-stryker." + StrykerVersion + ".nupkg";
        string nupkg = Path.Combine(realCache, "sy11a-test", "stryker", StrykerVersion, nupkgName);
        Assert.True(File.Exists(nupkg), $"the verified dotnet-stryker nupkg is missing at '{nupkg}': run `sy11a-test mutate --affected` once on a repository with a small or medium change to download it.");

        string versionDirectory = Path.Combine(cacheRoot, "sy11a-test", "stryker", StrykerVersion);
        string toolDirectory = Path.Combine(versionDirectory, "tool");
        _ = Directory.CreateDirectory(toolDirectory);
        File.Copy(nupkg, Path.Combine(versionDirectory, nupkgName));

        string toolPath = Path.Combine(toolDirectory, "dotnet-stryker");
        await File.WriteAllTextAsync(
            toolPath,
            "#!/bin/sh\nfor argument in \"$@\"; do printf '%s\\n' \"$argument\"; done > '" + argvFile + "'\n"
            + (output.Length > 0 ? "echo '" + output + "'\n" : string.Empty) + "exit 1\n",
            TestContext.Current.CancellationToken);
        File.SetUnixFileMode(toolPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
