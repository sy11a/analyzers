using System.Globalization;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Lint.Check;
using Sy11a.Lint.Report;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The profile overlay and the sandbox (decision 0009, 0006 step 4 S3). A profile check restores the profile package into
/// &lt;tempRoot&gt;/profile/ and writes the overlay &lt;tempRoot&gt;/profile/sy11a.profile.globalconfig; the inject targets load it
/// through the explicit <c>Sy11aInjectProfileGlobalConfig</c> property the gate passes (#516). The build runs in a sandbox that covers /tmp with a closed
/// tmpfs, so the directory must be bound back, and read-only (the build under check must not rewrite the overlay). The
/// sandboxed restore is the real step here: the same plan, the same bwrap, a repository whose Directory.Build.targets probes
/// the overlay path the way the inject does. (A whole CLI run cannot restore a profile from a fixture feed: the restore's
/// feed is the fixed GitHub Packages URL, issue 521.)
/// </summary>
public sealed class ProfileOverlaySandboxTests : IDisposable
{
    private const string Overlay = "is_global = true\nglobal_level = 150\ndotnet_diagnostic.IDE0008.severity = warning\n";

    // The path the inject targets load: the property the gate passes when a profile is named.
    private const string OverlayPathProperty = "$(Sy11aInjectProfileGlobalConfig)";

    // Any path pins the plan lists: the bwrap the sandbox carries is stamped unchanged, never built by the plan (#951).
    private const string AnyBubblewrap = "/usr/bin/bwrap";

    private readonly string _root;

    private readonly bool _underTmp;

    private readonly string _repository;

    private readonly string _tempRoot;

    private readonly string _packages;

    private readonly string _runDirectory;

    public ProfileOverlaySandboxTests()
    {
        // Under /tmp whatever TMPDIR says: only there does the sandbox hide the directory. Without a writable /tmp the root falls
        // back to the temp path, and the tests that run bwrap skip.
        (_root, _underTmp) = CreateRoot();
        _repository = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;
        _tempRoot = Directory.CreateDirectory(Path.Combine(_root, "temp")).FullName;
        _packages = Directory.CreateDirectory(Path.Combine(_root, "packages")).FullName;
        // Created: the restore plan writes its resolv.conf there (#1438 part b).
        _runDirectory = Directory.CreateDirectory(Path.Combine(_tempRoot, "run")).FullName;
    }

    private string ProfileDirectory => Path.Combine(_tempRoot, "profile");

    private string OverlayFile => Path.Combine(ProfileDirectory, "sy11a.profile.globalconfig");

    private string InjectFile => Path.Combine(_tempRoot, "sy11a.inject.props");

    private string ProbeFile => Path.Combine(_repository, "probe.txt");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task WhenTheProfileDirectoryExists_BothPlansBindItReadOnlyAsync()
    {
        await ArrangeAsync(withProfile: true, probeTargets: string.Empty);

        AssertBothPlansBindTheProfileDirectoryReadOnly();
    }

    [Fact]
    public async Task WithNoProfileNamed_BothPlansStillBindTheEmptyProfileDirectoryReadOnlyAsync()
    {
        await ArrangeAsync(withProfile: false, probeTargets: string.Empty);
        _ = Directory.CreateDirectory(ProfileDirectory);

        AssertBothPlansBindTheProfileDirectoryReadOnly();
    }

    [Fact]
    public async Task WhenTheProfileDirectoryIsMissing_BuildingTheSandboxArgumentsFailsClosedAsync()
    {
        await ArrangeAsync(withProfile: false, probeTargets: string.Empty);
        (BuildSandbox build, BuildSandbox restore) = BothPlans();

        Assert.Contains(ProfileDirectory, build.ReadOnlyPaths, StringComparer.Ordinal);
        foreach (BuildSandbox plan in new[] { build, restore })
        {
            BuildSandboxException exception = Assert.Throws<BuildSandboxException>(
                () => BuildSandboxArguments.Build(plan, _repository, "dotnet", ["build"]));
            Assert.Contains(ProfileDirectory, exception.Message, StringComparison.Ordinal);
        }
    }

    // The overlay is in the temp root's profile folder on the host; the sandboxed build can only see it through the bind. Without
    // the bind the inject's Exists() test on the property's path is false and the overlay is dropped without any message.
    [Fact]
    public async Task TheSandboxedBuildSeesTheOverlayTheInjectLoadsByTheGatesPropertyAsync()
    {
        RequireSandbox();
        BuildResult result = await ArrangeAndRestoreAsync(withProfile: true, ProbeOverlayTargets);

        Assert.True(result.ExitCode is 0, "the sandboxed restore failed." + Environment.NewLine + result.Output);
        // WriteLinesToFile splits Lines on ';', so the probe writes two lines.
        Assert.Equal(["exists=True", $"length={Overlay.Length.ToString(CultureInfo.InvariantCulture)}"], await File.ReadAllLinesAsync(ProbeFile, TestContext.Current.CancellationToken));
    }

    // The folder is read-only in the sandbox: a target of the repository under check that deletes or rewrites the overlay is
    // refused by the file system, which fails the build, and the overlay keeps its bytes.
    [Fact]
    public async Task ATargetReplacingTheOverlay_IsRefusedByTheReadOnlyProfileDirectoryAndFailsTheBuildAsync()
    {
        RequireSandbox();
        const string swap = """
            <Project>
              <PropertyGroup>
                <ProfileOverlayPath>OVERLAYPATH</ProfileOverlayPath>
              </PropertyGroup>
              <Target Name="ReplaceTheOverlay" BeforeTargets="Restore">
                <Delete Files="$(ProfileOverlayPath)" />
                <WriteLinesToFile File="$(ProfileOverlayPath)" Overwrite="true" Lines="is_global = true" />
              </Target>
            </Project>
            """;
        await RestoreIsRefusedAsync(withProfile: true, swap, "MSB3061");

        Assert.Equal(Overlay, await File.ReadAllTextAsync(OverlayFile, TestContext.Current.CancellationToken));
    }

    // No profile is named, so the profile directory is empty. The inject loads <dir>/profile/sy11a.profile.globalconfig whenever it
    // exists; were the directory writable in the sandbox, a build target could create that overlay and lower severities unscanned.
    [Fact]
    public async Task WithNoProfileNamed_ATargetCreatingTheOverlay_IsRefusedAndNothingAppearsOnTheHostAsync()
    {
        RequireSandbox();
        const string create = """
            <Project>
              <PropertyGroup>
                <ProfileOverlayPath>OVERLAYPATH</ProfileOverlayPath>
              </PropertyGroup>
              <Target Name="CreateTheOverlay" BeforeTargets="Restore">
                <WriteLinesToFile File="$(ProfileOverlayPath)" Overwrite="true" Lines="is_global = true;dotnet_diagnostic.IDE0008.severity = none" />
              </Target>
            </Project>
            """;
        await RestoreIsRefusedAsync(withProfile: false, create, "MSB3491");

        Assert.False(File.Exists(OverlayFile), "the build created the overlay on the host.");
        Assert.Empty(Directory.GetFileSystemEntries(ProfileDirectory));
    }

    private const string ProbeOverlayTargets = """
        <Project>
          <PropertyGroup>
            <ProfileOverlayPath>OVERLAYPATH</ProfileOverlayPath>
          </PropertyGroup>
          <Target Name="ProbeTheOverlay" BeforeTargets="Restore">
            <PropertyGroup>
              <OverlayLength Condition="Exists('$(ProfileOverlayPath)')">$([System.IO.File]::ReadAllText('$(ProfileOverlayPath)').Length)</OverlayLength>
            </PropertyGroup>
            <WriteLinesToFile File="$(MSBuildProjectDirectory)/probe.txt" Overwrite="true"
                              Lines="exists=$([System.IO.File]::Exists('$(ProfileOverlayPath)'));length=$(OverlayLength)" />
          </Target>
        </Project>
        """;

    // The build plan and the restore plan for a request over the real dotnet.
    private (BuildSandbox Build, BuildSandbox Restore) BothPlans()
    {
        BuildRequest request = Request(RealPackages.RealDotnet());
        return (BuildSandboxPlan.For(request, _runDirectory, AnyBubblewrap),
            BuildSandboxPlan.ForRestore(request, _runDirectory, AnyBubblewrap, AnyRestoreNetwork.Programs));
    }

    // Both plans bind the profile directory read-only and neither binds it writable.
    private void AssertBothPlansBindTheProfileDirectoryReadOnly()
    {
        (BuildSandbox build, BuildSandbox restore) = BothPlans();

        Assert.Contains(ProfileDirectory, build.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.Contains(ProfileDirectory, restore.ReadOnlyPaths, StringComparer.Ordinal);
        Assert.DoesNotContain(ProfileDirectory, build.WritablePaths, StringComparer.Ordinal);
        Assert.DoesNotContain(ProfileDirectory, restore.WritablePaths, StringComparer.Ordinal);
    }

    private static (string Root, bool UnderTmp) CreateRoot()
    {
        try
        {
            return (Directory.CreateDirectory(Path.Combine("/tmp", "sy11a-profile-sandbox-" + Guid.NewGuid().ToString("N"))).FullName, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (Directory.CreateTempSubdirectory("sy11a-profile-sandbox-").FullName, false);
        }
    }

    private void RequireSandbox()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the build sandbox is Linux only");
        Assert.SkipUnless(_underTmp && IsOnPath("bwrap"), "the sandbox needs bwrap and a writable /tmp");
    }

    // The bwrap the sandboxed restores start: resolved once with the repository as the root (#951, through #961's
    // ownership check); a host with no trusted, root-owned bwrap skips.
    private string Bubblewrap()
    {
        SandboxProgramResolution resolution = BuildSandboxProbe.ResolveBubblewrap(_repository);
        Assert.SkipUnless(resolution is { Refused: null, Path: { } }, "bwrap is not on a trusted PATH entry of this host");
        return resolution.Path;
    }

    private static bool IsOnPath(string name)
    {
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(directory => File.Exists(Path.Combine(directory, name)));
    }

    private async Task ArrangeAsync(bool withProfile, string probeTargets)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Combine(_repository, "App.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """, token);
        if (probeTargets.Length > 0)
        {
            await File.WriteAllTextAsync(Path.Combine(_repository, "Directory.Build.targets"), probeTargets.Replace("OVERLAYPATH", OverlayPathProperty, StringComparison.Ordinal), token);
        }

        _ = Directory.CreateDirectory(Path.Combine(_tempRoot, "tool"));
        await File.WriteAllTextAsync(Path.Combine(_tempRoot, "tool", "sy11a-lint.targets"), "<Project />", token);
        await File.WriteAllTextAsync(InjectFile, "<Project />", token);
        if (!withProfile)
        {
            return;
        }

        _ = Directory.CreateDirectory(ProfileDirectory);
        await File.WriteAllTextAsync(OverlayFile, Overlay, token);
    }

    // Arranges the repository (the profile directory exists, empty without a profile) and runs the gate's own restore of it in
    // the sandbox, with the inject file and the overlay path it hands over.
    private async Task<BuildResult> ArrangeAndRestoreAsync(bool withProfile, string probeTargets)
    {
        await ArrangeAsync(withProfile, probeTargets);
        _ = Directory.CreateDirectory(ProfileDirectory);

        string dotnet = RealPackages.RealDotnet();
        BuildRequest request = Request(dotnet);
        string bubblewrap = Bubblewrap();
        RestoreNetworkPrograms network = await AnyRestoreNetwork.RequireUsableAsync(_repository, bubblewrap, TestContext.Current.CancellationToken);
        return await BuildRunner.RestoreAsync(
            request.Target,
            request.TargetsPath,
            _runDirectory,
            _repository,
            dotnet,
            TestContext.Current.CancellationToken,
            buildProperties: null,
            InjectFile,
            BuildSandboxPlan.ForRestore(request, _runDirectory, bubblewrap, network),
            OverlayFile);
    }

    // Arranges and restores (ArrangeAndRestoreAsync) and expects the restore to fail on the read-only profile directory with the
    // MSBuild error of the probe's task.
    private async Task RestoreIsRefusedAsync(bool withProfile, string probeTargets, string msbuildError)
    {
        BuildResult result = await ArrangeAndRestoreAsync(withProfile, probeTargets);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Read-only file system", result.Output, StringComparison.Ordinal);
        Assert.Contains(msbuildError, result.Output, StringComparison.Ordinal);
    }

    private BuildRequest Request(string dotnet)
    {
        BuildRequest request = BuildRequestBuilder.Full(
            _repository,
            dotnet,
            new TrustRoots(_packages, Path.GetDirectoryName(dotnet)!, sdkVersion: null, _repository),
            tempRoot: _tempRoot,
            targetsPath: Path.Combine(_tempRoot, "tool", "sy11a-lint.targets"),
            policy: new PolicyResolution([], []));
        return request with { InjectFile = InjectFile };
    }
}
