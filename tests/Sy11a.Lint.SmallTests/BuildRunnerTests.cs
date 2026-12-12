using System.Runtime.Versioning;
using Sy11a.Gate;
using Sy11a.Gate.Workspace;
using Sy11a.Lint.Check;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The argument shapes of the gate's two dotnet invocations (decision 0009): the restore and the build share one -p: tail,
/// the restore records nothing, and the build does not restore again. A fake dotnet records its argv, so Unix hosts only.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class BuildRunnerTests : IDisposable
{
    private readonly string _scratch = Directory.CreateTempSubdirectory("sy11a-buildrunner-").FullName;

    public void Dispose() => Directory.Delete(_scratch, recursive: true);

    private string Dotnet() => FakeDotnets.Install(_scratch, "for a in \"$@\"; do printf '%s\\n' \"$a\"; done > \"${0%/*}/argv.log\"\nexit 0");

    private string[] Recorded() => File.ReadAllLines(Path.Combine(_scratch, "argv.log"));

    private async Task<string[]> RestoreAsync(IReadOnlyDictionary<string, string>? properties = null, string? injectFile = null, string? profileGlobalConfig = null)
    {
        string runDir = Path.Combine(_scratch, "run");
        _ = await BuildRunner.RestoreAsync("App.slnx", "/tool/sy11a-lint.targets", runDir, _scratch, Dotnet(), TestContext.Current.CancellationToken, properties, injectFile, profileGlobalConfig: profileGlobalConfig);
        return Recorded();
    }

    private async Task<string[]> BuildAsync(IReadOnlyDictionary<string, string>? properties = null, string? injectFile = null, string? profileGlobalConfig = null)
    {
        string runDir = Path.Combine(_scratch, "run");
        _ = await BuildRunner.RunAsync(BuildTool.Dotnet, "App.slnx", runDir, "/tool/sy11a-lint.targets", _scratch, Dotnet(), buildProperties: properties, injectFile: injectFile, profileGlobalConfig: profileGlobalConfig, msBuildPath: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken);
        return Recorded();
    }

    // The -p: switches, in order; the restore and the build must agree on them so both evaluate the projects alike.
    private static string[] PropertyTail(string[] arguments) => [.. arguments.Where(a => a.StartsWith("-p:", StringComparison.Ordinal))];

    [Fact]
    public async Task Restore_IsTheRestoreVerbWithoutALoggerOrNoIncrementalAsync()
    {
        string[] restore = await RestoreAsync();

        Assert.Equal("restore", restore[0]);
        Assert.Equal(Path.GetFullPath("App.slnx"), restore[1]);
        Assert.DoesNotContain(restore, a => a.StartsWith("-logger:", StringComparison.Ordinal));
        Assert.DoesNotContain("--no-incremental", restore, StringComparer.Ordinal);
        Assert.DoesNotContain("--no-restore", restore, StringComparer.Ordinal);
        Assert.Contains("-nodeReuse:false", restore, StringComparer.Ordinal);
    }

    [Fact]
    public async Task Build_DoesNotRestoreAgainAndKeepsTheLoggerAsync()
    {
        string[] build = await BuildAsync();

        Assert.Equal("build", build[0]);
        Assert.Contains("--no-restore", build, StringComparer.Ordinal);
        Assert.Contains("--no-incremental", build, StringComparer.Ordinal);
        Assert.Contains(build, a => a.StartsWith("-logger:Sy11a.Gate.BuildLogger.Sy11aBuildLogger,", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RestoreAndBuild_ShareTheSamePropertySwitchesAsync()
    {
        Dictionary<string, string> properties = new(StringComparer.Ordinal) { ["Configuration"] = "Release", ["Zeta"] = "a;b" };

        string[] restore = await RestoreAsync(properties, "/tmp/t/inject/sy11a.inject.props");
        string[] build = await BuildAsync(properties, "/tmp/t/inject/sy11a.inject.props");

        string[] tail = PropertyTail(build);
        Assert.Equal(tail, PropertyTail(restore));
        Assert.Contains("-p:CustomAfterDirectoryBuildTargets=/tool/sy11a-lint.targets", tail, StringComparer.Ordinal);
        Assert.Contains("-p:Sy11aInjectFile=/tmp/t/inject/sy11a.inject.props", tail, StringComparer.Ordinal);
        Assert.Equal("-p:Configuration=Release", tail[0]);
    }

    [Fact]
    public async Task RestoreAndBuild_WithoutPropertiesStillShareTheLintSwitchesAsync()
    {
        string[] restore = await RestoreAsync();
        string[] build = await BuildAsync();

        Assert.Equal(PropertyTail(build), PropertyTail(restore));
        Assert.Equal(3, PropertyTail(build).Length);
    }

    // #516: the inject targets load the profile overlay through one property, passed only when a profile is named. A run
    // that names none passes no such switch, so a file planted at the overlay's usual path is never loaded.
    [Fact]
    public async Task RestoreAndBuild_WithAProfileOverlay_PassItByTheExplicitPropertyAsync()
    {
        const string Overlay = "/tmp/t/inject/profile/sy11a.profile.globalconfig";

        string[] restore = await RestoreAsync(injectFile: "/tmp/t/inject/sy11a.inject.props", profileGlobalConfig: Overlay);
        string[] build = await BuildAsync(injectFile: "/tmp/t/inject/sy11a.inject.props", profileGlobalConfig: Overlay);

        Assert.Equal("-p:Sy11aInjectProfileGlobalConfig=" + Overlay, PropertyTail(build)[^1]);
        Assert.Equal(PropertyTail(build), PropertyTail(restore));
    }

    [Fact]
    public async Task RestoreAndBuild_WithNoProfileNamed_PassTheOverlayPropertyEmptyAsync()
    {
        string[] restore = await RestoreAsync(injectFile: "/tmp/t/inject/sy11a.inject.props");
        string[] build = await BuildAsync(injectFile: "/tmp/t/inject/sy11a.inject.props");

        Assert.Equal("-p:Sy11aInjectProfileGlobalConfig=", PropertyTail(build)[^1]);
        Assert.Equal("-p:Sy11aInjectFile=/tmp/t/inject/sy11a.inject.props", PropertyTail(build)[^2]);
        Assert.Equal(PropertyTail(build), PropertyTail(restore));
    }

    [Fact]
    public async Task RestoreAndBuild_WithoutAnInjectFile_PassNoOverlayPropertyAsync()
    {
        string[] restore = await RestoreAsync();
        string[] build = await BuildAsync();

        Assert.DoesNotContain(restore, a => a.Contains("Sy11aInjectProfileGlobalConfig", StringComparison.Ordinal));
        Assert.DoesNotContain(build, a => a.Contains("Sy11aInjectProfileGlobalConfig", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RestoreAndBuild_WithAnOverlayPathCarryingMsBuildSyntax_EscapeItAsync()
    {
        const string Overlay = "/tmp/a;b%c,d/inject/profile/sy11a.profile.globalconfig";

        string[] build = await BuildAsync(injectFile: "/tmp/t/inject/sy11a.inject.props", profileGlobalConfig: Overlay);

        Assert.Equal("-p:Sy11aInjectProfileGlobalConfig=/tmp/a%3Bb%25c%2Cd/inject/profile/sy11a.profile.globalconfig", PropertyTail(build)[^1]);
    }

    // #482: the skip text the logger parses is English only, so the language pin is set on sandboxed runs only. #1246 ruling 1:
    // the import events feed every run's import list, so MSBUILDLOGIMPORTS reaches every restore and build, as
    // MSBUILDLOGTASKINPUTS does.
    private string EnvironmentDotnet()
    {
        return FakeDotnets.Install(
            _scratch,
            "echo \"imports=${MSBUILDLOGIMPORTS-absent};lang=${DOTNET_CLI_UI_LANGUAGE-absent};inputs=$MSBUILDLOGTASKINPUTS\" > \"${0%/*}/env.log\"\nexit 0");
    }

    private string RecordedEnvironment() => File.ReadAllText(Path.Combine(_scratch, "env.log")).Trim();

    // A real bwrap sandbox whose only writable path is the scratch directory, where the fake dotnet leaves its env.log.
    // The sandbox carries the bwrap full path resolved once with the trusted PATH (#951, through #961's ownership
    // check), the way the sandbox decision does.
    private static async Task<BuildSandbox> RequireSandboxAsync(string scratch, CancellationToken cancellationToken)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        string? bubblewrap = BuildSandboxProbe.ResolveBubblewrap(scratch).Path;
        Assert.SkipUnless(bubblewrap is not null && await BuildSandboxProbe.IsAvailableAsync(bubblewrap, BuildSandboxProbe.ProbeTimeout, cancellationToken), "bwrap is not usable on this host");
        return new BuildSandbox([], [scratch], bubblewrap);
    }

    [Fact]
    public async Task Build_Unsandboxed_SetsTheTaskInputsAndImportLoggingButNoLanguageEnvironmentAsync()
    {
        _ = await BuildRunner.RunAsync(BuildTool.Dotnet, "App.slnx", Path.Combine(_scratch, "run"), "/tool/sy11a-lint.targets", _scratch, EnvironmentDotnet(), buildProperties: null, injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: null, cancellationToken: TestContext.Current.CancellationToken);

        // B1 (#1246 ruling 1): the import events are on for an unsandboxed run too; the language pin stays sandbox-only.
        Assert.Equal("imports=1;lang=absent;inputs=1", RecordedEnvironment());
    }

    [Fact]
    public async Task Restore_Unsandboxed_SetsTheTaskInputsAndImportLoggingButNoLanguageEnvironmentAsync()
    {
        _ = await BuildRunner.RestoreAsync("App.slnx", "/tool/sy11a-lint.targets", Path.Combine(_scratch, "run"), _scratch, EnvironmentDotnet(), TestContext.Current.CancellationToken);

        // B1 (#1246 ruling 1): the import events are on for an unsandboxed run too; the language pin stays sandbox-only.
        Assert.Equal("imports=1;lang=absent;inputs=1", RecordedEnvironment());
    }

    [Fact]
    public async Task Build_Sandboxed_CarriesTheImportLoggingAndEnglishMessageEnvironmentAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        BuildSandbox sandbox = await RequireSandboxAsync(_scratch, ct);

        _ = await BuildRunner.RunAsync(BuildTool.Dotnet, "App.slnx", Path.Combine(_scratch, "run"), "/tool/sy11a-lint.targets", _scratch, EnvironmentDotnet(), buildProperties: null, injectFile: null, profileGlobalConfig: null, msBuildPath: null, sandbox: sandbox, cancellationToken: ct);

        Assert.Equal("imports=1;lang=en-US;inputs=1", RecordedEnvironment());
    }

    [Fact]
    public async Task Restore_Sandboxed_CarriesTheImportLoggingAndEnglishMessageEnvironmentAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        BuildSandbox sandbox = await RequireSandboxAsync(_scratch, ct);

        _ = await BuildRunner.RestoreAsync("App.slnx", "/tool/sy11a-lint.targets", Path.Combine(_scratch, "run"), _scratch, EnvironmentDotnet(), ct, sandbox: sandbox);

        Assert.Equal("imports=1;lang=en-US;inputs=1", RecordedEnvironment());
    }
}
