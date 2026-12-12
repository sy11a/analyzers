using System.Diagnostics;
using Sy11a.Gate;
using Sy11a.Gate.Workspace;

namespace Sy11a.Lint.Tests;

/// <summary>
/// The environment every child dotnet of the gate (build, graph reader, trust queries) gets: an allowlist, a rebuilt PATH.
/// </summary>
[Collection(SerialName)]
public sealed class GateEnvironmentTests : IDisposable
{
    // The serial collection of the rows that plant the interpreter class (InterpreterClassProbe): the plant is
    // process-wide, so nothing else in the assembly runs beside them (EnvironmentScope.cs).
    public const string SerialName = "InterpreterClassProbe";

    [CollectionDefinition(SerialName, DisableParallelization = true)]
    public sealed class Serial;

    private static readonly string[] _probeNames =
    [
        "SY11A_TEST_PLAIN",
        "MSBUILDSY11ATEST",
        "DOTNET_SY11ATEST",
        "GIT_SY11ATEST",
        "LC_SY11ATEST",
        "NUGET_CREDENTIALPROVIDER_SY11ATEST",
        "VSS_NUGET_SY11ATEST",
    ];

    private readonly EnvironmentScope _probes = new([.. _probeNames.Select(name => (name, (string?)"probe"))]);

    public void Dispose() => _probes.Dispose();

    private static ProcessStartInfo Apply(string dotnetPath)
    {
        ProcessStartInfo startInfo = new(dotnetPath) { UseShellExecute = false };
        GateEnvironment.ApplyAllowlist(startInfo, dotnetPath);
        return startInfo;
    }

    [Theory]
    [InlineData("SY11A_TEST_PLAIN")]
    [InlineData("MSBUILDSY11ATEST")]
    [InlineData("DOTNET_SY11ATEST")]
    [InlineData("GIT_SY11ATEST")]
    public void VariablesOutsideTheAllowlist_DoNotReachTheChild(string name) =>
        Assert.False(Apply("/opt/dotnet/dotnet").Environment.ContainsKey(name));

    [Theory]
    [InlineData("LC_SY11ATEST")]
    [InlineData("NUGET_CREDENTIALPROVIDER_SY11ATEST")]
    [InlineData("VSS_NUGET_SY11ATEST")]
    public void AllowlistedPrefixes_ReachTheChildVerbatim(string name) =>
        Assert.Equal("probe", Apply("/opt/dotnet/dotnet").Environment[name]);

    [Fact]
    public void WellKnownHostVariablesTheBuildNeeds_AreForwarded()
    {
        string? home = Environment.GetEnvironmentVariable("HOME");
        Assert.SkipWhen(string.IsNullOrEmpty(home), "HOME is not set on this host.");

        ProcessStartInfo startInfo = Apply("/opt/dotnet/dotnet");

        Assert.Equal(home, startInfo.Environment["HOME"], StringComparer.Ordinal);
    }

    [Fact]
    public void DotnetRootAndMsbuildVariablesOfTheHost_AreNeverForwarded()
    {
        ProcessStartInfo startInfo = Apply("/opt/dotnet/dotnet");

        string[] leaked =
        [
            .. startInfo.Environment.Keys.Where(k =>
                k.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)
                || k.StartsWith("DOTNET_ROOT", StringComparison.OrdinalIgnoreCase)
                || k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)),
        ];
        Assert.Empty(leaked);
    }

    [Fact]
    public void Path_IsTheTrustedDotnetFolderThenTheSystemFolders()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the Linux system folders");

        ProcessStartInfo startInfo = Apply("/opt/dotnet/dotnet");

        Assert.Equal("/opt/dotnet:/usr/bin:/bin", startInfo.Environment["PATH"], StringComparer.Ordinal);
    }

    [Fact]
    public void Path_OfTheHostIsDropped()
    {
        string? hostPath = Environment.GetEnvironmentVariable("PATH");

        ProcessStartInfo startInfo = Apply("/opt/dotnet/dotnet");

        Assert.NotEqual(hostPath, startInfo.Environment["PATH"], StringComparer.Ordinal);
    }

    [Fact]
    public void TheInterpreterClassOfTheHost_NeverReachesTheChild()
    {
        using InterpreterClassProbe probe = new();

        ProcessStartInfo startInfo = Apply("/opt/dotnet/dotnet");

        Assert.Empty(InterpreterClassProbe.Leaked(startInfo.Environment.Keys));
    }

    // ---- #1391: a run that resolved its temp directory hands its host-side children that directory as TMPDIR ----

    private const string HostTemporaryDirectory = "/sy11a-host-tmp";

    private static string ChildTemporaryDirectory() => Apply("/opt/dotnet/dotnet").Environment["TMPDIR"]!;

    private static void RequireLinux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the run temp directory scope is the sandboxed platform's (Linux only); elsewhere it is a no-op.");

    [Fact]
    public void InsideARunTempDirectoryScope_TheChildGetsTheRunsDirectoryNotTheHostTmpdir()
    {
        RequireLinux();
        using EnvironmentScope host = new(("TMPDIR", HostTemporaryDirectory));
        using IDisposable run = GateEnvironment.UseRunTempDirectory("/r");

        Assert.Equal("/r", ChildTemporaryDirectory());
    }

    // With no scope (row 4), and after a scope is disposed (row 2), the child gets the host TMPDIR verbatim.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OutsideARunTempDirectoryScope_TheChildGetsTheHostTmpdirVerbatim(bool scopeOpenedAndDisposed)
    {
        using EnvironmentScope host = new(("TMPDIR", HostTemporaryDirectory));
        if (scopeOpenedAndDisposed)
        {
            GateEnvironment.UseRunTempDirectory("/r").Dispose();
        }

        Assert.Equal(HostTemporaryDirectory, ChildTemporaryDirectory());
    }

    // Two runs in one process (the in-process test hosts) each hand their children their own directory: both scopes are
    // open at once (each flow waits until the other has opened its scope), and each flow reads its own value.
    [Fact]
    public async Task TwoConcurrentRunTempDirectoryScopes_EachFlowSeesItsOwnDirectoryAsync()
    {
        RequireLinux();
        using EnvironmentScope host = new(("TMPDIR", HostTemporaryDirectory));
        TaskCompletionSource firstOpened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondOpened = new(TaskCreationOptions.RunContinuationsAsynchronously);

        string[] seen = await Task.WhenAll(
            Task.Run(async () => await ChildTemporaryDirectoryInScopeAsync("/run-a", firstOpened, secondOpened), TestContext.Current.CancellationToken),
            Task.Run(async () => await ChildTemporaryDirectoryInScopeAsync("/run-b", secondOpened, firstOpened), TestContext.Current.CancellationToken));

        Assert.Equal(["/run-a", "/run-b"], seen);
        Assert.Equal(HostTemporaryDirectory, ChildTemporaryDirectory());
    }

    // Scopes ended twice or out of order (#1391, the review's minor): `steps` opens (+name, directory /name) or disposes
    // (-name) scopes in turn, and after each step the child's TMPDIR is the nearest scope still open (`host`: none open, the
    // host TMPDIR). A second Dispose is a no-op, and an outer scope ended before an inner one never comes back over it.
    [Theory]
    [InlineData("+a +b -b +c -b -c -a", "/a /b /a /c /c /a host")]
    [InlineData("+a +b -a -b", "/a /b /b host")]
    [InlineData("+a +b +c -b -c -a", "/a /b /c /c /a host")]
    public void RunTempDirectoryScopesEndedTwiceOrOutOfOrder_LeaveTheNearestOpenScope(string steps, string expected)
    {
        RequireLinux();
        using EnvironmentScope host = new(("TMPDIR", HostTemporaryDirectory));
        Dictionary<string, IDisposable> scopes = [with(StringComparer.Ordinal)];
        List<string> seen = [];
        try
        {
            foreach (string step in steps.Split(' '))
            {
                string name = step[1..];
                if (step[0] is '+')
                {
                    scopes[name] = GateEnvironment.UseRunTempDirectory("/" + name);
                }
                else
                {
                    scopes[name].Dispose();
                }

                string child = ChildTemporaryDirectory();
                seen.Add(string.Equals(child, HostTemporaryDirectory, StringComparison.Ordinal) ? "host" : child);
            }
        }
        finally
        {
            foreach (IDisposable scope in scopes.Values)
            {
                scope.Dispose();
            }
        }

        Assert.Equal(expected.Split(' '), seen, StringComparer.Ordinal);
    }

    private static async Task<string> ChildTemporaryDirectoryInScopeAsync(string directory, TaskCompletionSource opened, TaskCompletionSource otherOpened)
    {
        using IDisposable run = GateEnvironment.UseRunTempDirectory(directory);
        opened.SetResult();
        await otherOpened.Task.WaitAsync(TestContext.Current.CancellationToken);
        return ChildTemporaryDirectory();
    }

    // WorkspaceTempRoot.Open (the profile run's temp root): the child's TMPDIR is the directory the root was created under,
    // the resolved TMPDIR; Dispose ends the scope and removes the root.
    [Fact]
    public void AWorkspaceRunTempRoot_HandsTheChildItsParentAsTmpdirAndDisposeRemovesIt()
    {
        RequireLinux();
        string repository = Directory.CreateTempSubdirectory("sy11a-open-repo-").FullName;
        try
        {
            string fullPath;
            using (WorkspaceRunTempRoot tempRoot = WorkspaceTempRoot.Open(repository, "sy11a-open-test-"))
            {
                fullPath = tempRoot.FullPath;
                Assert.True(Directory.Exists(fullPath));
                Assert.Equal(Path.GetDirectoryName(fullPath), ChildTemporaryDirectory());
                Assert.Equal(PathHelper.ResolveFinal(Path.GetTempPath()), Path.GetDirectoryName(fullPath));
            }

            Assert.False(Directory.Exists(fullPath));
        }
        finally
        {
            Directory.Delete(repository, recursive: true);
        }
    }
}
