using System.Globalization;
using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The SDK pin of the workspace load runs on EVERY load of a run, not only on the one that registers MSBuild (#1369, the Opus
/// review's M1): <c>sy11a-arch debt A B</c> loads two targets in one process, each in its own workspace whose build host picks
/// the SDK for that target's directory. A later target whose SDK is not the one MSBuild is registered on is refused SY-SANDBOX
/// (exit 2, the manifest untouched), two targets on the same SDK load as before, and a later target whose <c>global.json</c>
/// <c>sdk.paths</c> names a repository-local <c>./.dotnet</c> never starts that dotnet. The tool runs as a child process (it
/// registers MSBuild in a process of its own) from the repository root, under a test-owned <c>XDG_CACHE_HOME</c>; the restore
/// runs in the build sandbox, so a host without a usable bwrap skips the rows.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BuildHostSdkPinTests : IDisposable
{
    private const string Manifest = "version: 1\nrules: []\n";

    private readonly TempDirectory _temp = new();

    private readonly string _dotnet = DotnetHost.Resolve();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Repository => _temp.Combine("repo");

    // The SDK versions the trusted dotnet carries, newest first.
    private List<Version> Sdks()
    {
        List<Version> versions = [];
        foreach (string directory in Directory.EnumerateDirectories(TrustedSdkRoot))
        {
            if (Version.TryParse(Path.GetFileName(directory), out Version? version))
            {
                versions.Add(version);
            }
        }

        return [.. versions.OrderDescending()];
    }

    private string TrustedSdkRoot => Path.Combine(Path.GetDirectoryName(PathHelper.ResolveFinal(_dotnet))!, "sdk");

    private string SdkDirectory(Version version) => Path.Combine(TrustedSdkRoot, version.ToString());

    private static string Project(Version sdk)
    {
        string framework = string.Create(CultureInfo.InvariantCulture, $"net{sdk.Major}.0");
        return $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>{framework}</TargetFramework>\n  </PropertyGroup>\n</Project>\n";
    }

    private static string GlobalJson(Version sdk, string? paths = null)
    {
        string version = sdk.ToString();
        string pathsMember = paths is null ? string.Empty : $", \"paths\": [\"{paths}\"]";
        return $"{{ \"sdk\": {{ \"version\": \"{version}\", \"rollForward\": \"disable\"{pathsMember} }} }}\n";
    }

    // <name>/<name>.csproj with a global.json beside it that pins `sdk`; the project's path.
    private string Target(string name, Version sdk)
    {
        _ = _temp.WriteFile($"repo/{name}/global.json", GlobalJson(sdk));
        return _temp.WriteFile($"repo/{name}/{name}.csproj", Project(sdk));
    }

    // The repository (git, the manifest at its root) and `debt` over the targets, run from the repository root.
    private async Task<CommandRun> DebtAsync(params string[] targets)
    {
        _ = _temp.WriteFile("repo/architecture.yaml", Manifest);
        CommandRun init = await CommandRunner.RunAsync("git", ["init", "-q"], Repository, CommandRunner.NoEnvironment, Token);
        Assert.True(init.ExitCode is 0, init.Describe());
        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            ["XDG_CACHE_HOME"] = Directory.CreateDirectory(_temp.Combine("cache")).FullName,
        };

        CommandRun run = await CommandRunner.RunAsync("dotnet", [ArchTool.ToolPath, "debt", .. targets], Repository, environment, Token);
        Assert.False(run.Error.Contains("Unhandled exception.", StringComparison.Ordinal), "sy11a-arch crashed: " + run.Describe());
        return run;
    }

    // `debt` over the targets as in DebtAsync, asserted to exit with `exitCode`.
    private async Task<CommandRun> DebtExitingAsync(int exitCode, params string[] targets)
    {
        CommandRun run = await DebtAsync(targets);
        Assert.True(run.ExitCode == exitCode, run.Describe());
        return run;
    }

    // The SY-SANDBOX refusal of `target`, whose SDK MSBuildLocator chose is `chosen`, while MSBuild is registered on `registered`.
    private void AssertSdkRefusal(CommandRun run, string target, Version chosen, Version registered)
    {
        Assert.Contains(
            $"sy11a-arch: SY-SANDBOX: the SDK MSBuildLocator chose for {Path.GetDirectoryName(target)} ({SdkDirectory(chosen)}",
            run.Error,
            StringComparison.Ordinal);
        Assert.Contains($"is not the one MSBuild is registered on in this process ({SdkDirectory(registered)}", run.Error, StringComparison.Ordinal);
    }

    private async Task<bool> ManifestUntouchedAsync()
        => string.Equals(Manifest, await File.ReadAllTextAsync(Path.Combine(Repository, "architecture.yaml"), Token), StringComparison.Ordinal);

    // The vacuity row of M1: the second target pins another SDK of the trusted dotnet. On the base commit the second load
    // skipped the query once MSBuild was registered, and its build host ran that other SDK's MSBuild.
    [Fact]
    public async Task Debt_ASecondTargetOnAnotherSdk_IsRefusedSySandboxAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_temp.Path);
        List<Version> sdks = Sdks();
        Assert.SkipWhen(sdks.Count < 2, "the trusted dotnet carries one SDK only");
        string first = Target("A", sdks[0]);
        string second = Target("B", sdks[1]);

        CommandRun run = await DebtExitingAsync(2, first, second);

        AssertSdkRefusal(run, second, chosen: sdks[1], registered: sdks[0]);
        Assert.DoesNotContain("SY-LOAD", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("counts:", run.Output, StringComparison.Ordinal);
        Assert.True(await ManifestUntouchedAsync(), "the manifest changed");
    }

    // P1 (#1383, S2b): ONE target, a solution whose second project's own folder has a global.json that pins the other SDK of
    // the trusted dotnet. The load child asks for every directory the solution lists, not only the target's: SY-SANDBOX, exit
    // 2, naming that folder. On the base commit only the target's directory was asked, and the load went on (exit 0) with a
    // build host on another MSBuild.
    [Fact]
    public async Task Debt_ASolutionWhoseProjectFolderPinsAnotherSdk_IsRefusedSySandboxAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_temp.Path);
        List<Version> sdks = Sdks();
        Assert.SkipWhen(sdks.Count < 2, "the trusted dotnet carries one SDK only");
        _ = _temp.WriteFile("repo/global.json", GlobalJson(sdks[0]));
        _ = _temp.WriteFile("repo/A/A.csproj", Project(sdks[0]));
        string second = Target("B", sdks[1]);
        string solution = _temp.WriteFile("repo/Fixture.slnx", "<Solution>\n  <Project Path=\"A/A.csproj\" />\n  <Project Path=\"B/B.csproj\" />\n</Solution>\n");

        CommandRun run = await DebtExitingAsync(2, solution);

        AssertSdkRefusal(run, second, chosen: sdks[1], registered: sdks[0]);
        Assert.DoesNotContain("counts:", run.Output, StringComparison.Ordinal);
        Assert.True(await ManifestUntouchedAsync(), "the manifest changed");
    }

    // The control: the pin on every load does not refuse a second target on the SDK MSBuild is registered on.
    [Fact]
    public async Task Debt_TwoTargetsOnTheSameSdk_BothLoadAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_temp.Path);
        Version sdk = Sdks()[0];

        CommandRun run = await DebtExitingAsync(0, Target("A", sdk), Target("B", sdk));

        Assert.DoesNotContain("SY-SANDBOX", run.Error, StringComparison.Ordinal);
        Assert.Contains("counts: added=0", run.Output, StringComparison.Ordinal);
    }

    // The review's attack shape: the second target's global.json names a repository-local ./.dotnet in `sdk.paths`, holding a
    // stand-in of the trusted SDK (a real copy of its dotnet.dll, so no link resolves back to the trusted one) and a `dotnet`
    // that writes a marker. The run never starts that dotnet: either the SDK MSBuildLocator chose is the trusted one (with
    // Microsoft.Build.Locator 1.11.2 and hostfxr 10.0 the query does not honour `sdk.paths`, measured on 2026-11-22) or the
    // pin on that load refuses it SY-SANDBOX.
    [Fact]
    public async Task Debt_ASecondTargetWhoseSdkPathsNameARepositoryLocalDotnet_NeverStartsItAsync()
    {
        await RestoreSandboxHost.SkipUnlessSandboxAsync(_temp.Path);
        Version sdk = Sdks()[0];
        string first = Target("A", sdk);
        string second = _temp.WriteFile("repo/B/B.csproj", Project(sdk));
        _ = _temp.WriteFile("repo/B/global.json", GlobalJson(sdk, ".dotnet"));
        string marker = _temp.Combine("repository-dotnet.ran");
        PlantRepositoryDotnet(_temp.Combine("repo", "B", ".dotnet"), sdk, marker);

        CommandRun run = await DebtAsync(first, second);

        Assert.False(File.Exists(marker), "the repository-local dotnet ran: " + run.Describe());
        Assert.True(run.ExitCode is 0 || run.Error.Contains("sy11a-arch: SY-SANDBOX: ", StringComparison.Ordinal), run.Describe());
    }

    private void PlantRepositoryDotnet(string root, Version sdk, string marker)
    {
        string trustedSdk = SdkDirectory(sdk);
        string standIn = Directory.CreateDirectory(Path.Combine(root, "sdk", sdk.ToString())).FullName;
        foreach (string entry in Directory.EnumerateFileSystemEntries(trustedSdk))
        {
            string name = Path.GetFileName(entry);
            if (name is "dotnet.dll")
            {
                File.Copy(entry, Path.Combine(standIn, name));
            }
            else if (Directory.Exists(entry))
            {
                _ = Directory.CreateSymbolicLink(Path.Combine(standIn, name), entry);
            }
            else
            {
                _ = File.CreateSymbolicLink(Path.Combine(standIn, name), entry);
            }
        }

        string dotnet = Path.Combine(root, "dotnet");
        File.WriteAllText(dotnet, $"#!/bin/sh\necho ran >> '{marker}'\nexec '{PathHelper.ResolveFinal(_dotnet)}' \"$@\"\n");
        File.SetUnixFileMode(dotnet, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
