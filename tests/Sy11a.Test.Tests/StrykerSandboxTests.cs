using Sy11a.Gate;
using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

public sealed class StrykerSandboxTests
{
    private const string VersionDirectory = "/cache/sy11a-test/stryker/5.0.0";
    private const string RunDirectory = "/tmp-host/sy11a/stryker/run1";

    private static List<string> BuildForMutate()
    {
        return BubblewrapArguments.Build(
            repositoryRoot: "/repo",
            overlaySource: "/repo",
            bindPath: RunDirectory,
            workingDirectory: "/repo/src/Lib.Tests",
            extraReadOnlyBinds: [(VersionDirectory, VersionDirectory)],
            command: [$"{VersionDirectory}/tool/dotnet-stryker", "--config-file", $"{RunDirectory}/stryker-config.json"]);
    }

    private static int IndexOfTriple(List<string> arguments, string flag, string first, string second)
    {
        for (int i = 0; i + 2 < arguments.Count; i++)
        {
            if (string.Equals(arguments[i], flag, StringComparison.Ordinal)
                && string.Equals(arguments[i + 1], first, StringComparison.Ordinal)
                && string.Equals(arguments[i + 2], second, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    [Fact]
    public void Build_BindsThePerRunDirectoryAfterTheTmpfs()
    {
        List<string> arguments = BuildForMutate();

        int tmpfs = arguments.IndexOf("--tmpfs");
        int bind = IndexOfTriple(arguments, "--bind", RunDirectory, RunDirectory);

        Assert.True(tmpfs >= 0);
        Assert.Equal("/tmp", arguments[tmpfs + 1]);
        Assert.True(bind > tmpfs, "the per-run directory must be bound after the tmpfs on /tmp, or the tmpfs hides it");
    }

    [Fact]
    public void Build_BindsTheStrykerVersionDirectoryReadOnly()
    {
        List<string> arguments = BuildForMutate();

        int versionBind = IndexOfTriple(arguments, "--ro-bind", VersionDirectory, VersionDirectory);

        Assert.True(versionBind > arguments.IndexOf("--tmpfs"));
        Assert.True(versionBind > IndexOfTriple(arguments, "--bind", RunDirectory, RunDirectory));
        Assert.Equal(-1, IndexOfTriple(arguments, "--bind", VersionDirectory, VersionDirectory));
    }

    [Fact]
    public void Build_BindsAPackagesFolderUnderTmpReadOnlyAfterTheTmpfsAndTheVersionFolder()
    {
        const string packages = "/tmp/sy11a-nuget/packages";

        List<string> arguments = BubblewrapArguments.Build(
            "/repo", "/repo", RunDirectory, "/repo/src/Lib.Tests", [(VersionDirectory, VersionDirectory), (packages, packages)], ["cmd"]);

        int packagesBind = IndexOfTriple(arguments, "--ro-bind", packages, packages);
        Assert.True(packagesBind > arguments.IndexOf("--tmpfs"), "a bind under /tmp must follow the tmpfs on /tmp, or the tmpfs hides it");
        Assert.True(packagesBind > IndexOfTriple(arguments, "--ro-bind", VersionDirectory, VersionDirectory));
        Assert.Equal(-1, IndexOfTriple(arguments, "--bind", packages, packages));
    }

    [Fact]
    public void Build_BindsTheCanonicalSourceAtTheRawDestination()
    {
        List<string> arguments = BubblewrapArguments.Build(
            "/repo", "/repo", RunDirectory, "/repo", [("/tmp/real/packages", "/tmp/link/packages")], ["cmd"]);

        Assert.True(IndexOfTriple(arguments, "--ro-bind", "/tmp/real/packages", "/tmp/link/packages") > arguments.IndexOf("--tmpfs"));
    }

    [Fact]
    public void Build_UnsharesThePidNamespaceRightAfterTheNetworkNamespace()
    {
        List<string> arguments = BuildForMutate();

        Assert.Equal(1, arguments.Count(argument => string.Equals(argument, "--unshare-pid", StringComparison.Ordinal)));
        Assert.Equal(arguments.IndexOf("--unshare-net") + 1, arguments.IndexOf("--unshare-pid"));
    }

    [Fact]
    public void Build_OrdersTheSandboxFlagsTheRepositoryBindsAndTheCommand()
    {
        List<string> arguments = BuildForMutate();
        string[] homeTmpfs = HomeTmpfsArguments.Each("--tmpfs");

        Assert.Equal(
            ["--unshare-user", "--unshare-net", "--unshare-pid", "--unshare-ipc", "--new-session", "--die-with-parent", "--ro-bind", "/", "/", "--dev", "/dev", "--proc", "/proc", "--tmpfs", "/tmp", "--tmpfs", "/run"],
            arguments.Take(17),
            StringComparer.Ordinal);
        Assert.Equal(homeTmpfs, arguments.Skip(17).Take(homeTmpfs.Length), StringComparer.Ordinal);
        Assert.Equal(
            ["--ro-bind", "/repo", "/repo", "--overlay-src", "/repo", "--tmp-overlay", "/repo"],
            arguments.Skip(17 + homeTmpfs.Length).Take(7),
            StringComparer.Ordinal);
        Assert.Equal(
            [
                "--setenv", "TMPDIR", "/tmp", "--setenv", "DOTNET_EnableDiagnostics", "0", "--setenv", "XDG_RUNTIME_DIR", "/tmp",
                "--unsetenv", "TESTINGPLATFORM_PIPE_DIRECTORY", "--unsetenv", "DOTNET_CLI_TEST_COMMAND_WORKING_DIRECTORY",
                "--chdir", "/repo/src/Lib.Tests", "--",
            ],
            arguments.Skip(arguments.IndexOf("--setenv")).Take(16),
            StringComparer.Ordinal);
        Assert.Equal(
            [$"{VersionDirectory}/tool/dotnet-stryker", "--config-file", $"{RunDirectory}/stryker-config.json"],
            arguments.TakeLast(3),
            StringComparer.Ordinal);
    }

    // #1485: DOTNET_EnableDiagnostics=0 sits between the temp directory and the runtime directory.
    [Fact]
    public void Build_SetsTheDiagnosticsOffAndTheRuntimeDirectoryToTheTmpfsRightAfterTheTempDirectory()
    {
        List<string> arguments = BuildForMutate();

        int tempDirectory = IndexOfTriple(arguments, "--setenv", "TMPDIR", "/tmp");
        int diagnostics = IndexOfTriple(arguments, "--setenv", "DOTNET_EnableDiagnostics", "0");
        int runtimeDirectory = IndexOfTriple(arguments, "--setenv", "XDG_RUNTIME_DIR", "/tmp");
        int unsetPipeDirectory = arguments.IndexOf("--unsetenv");

        Assert.True(tempDirectory >= 0);
        Assert.Equal(tempDirectory + 3, diagnostics);
        Assert.Equal(diagnostics + 3, runtimeDirectory);
        Assert.True(runtimeDirectory + 2 < unsetPipeDirectory, "the runtime directory is set before the pipe directory is unset");
        Assert.Equal("TESTINGPLATFORM_PIPE_DIRECTORY", arguments[unsetPipeDirectory + 1]);
    }

    [Fact]
    public void Build_WithoutExtraBinds_HasNoSecondReadOnlyBind()
    {
        List<string> arguments = BubblewrapArguments.Build("/repo", "/repo", RunDirectory, "/repo", [], ["cmd"]);

        Assert.Equal(2, arguments.Count(a => string.Equals(a, "--ro-bind", StringComparison.Ordinal)));
        Assert.Equal("cmd", arguments[^1]);
    }

    [Fact]
    public void Build_RejectsAnEmptyExtraBind()
    {
        _ = Assert.Throws<ArgumentException>(
            () => BubblewrapArguments.Build("/repo", "/repo", RunDirectory, "/repo", [(string.Empty, "/x")], ["cmd"]));
        _ = Assert.Throws<ArgumentException>(
            () => BubblewrapArguments.Build("/repo", "/repo", RunDirectory, "/repo", [("/x", string.Empty)], ["cmd"]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task RunAsync_RejectsANonPositiveTimeout_BeforeStartingAnythingAsync(int seconds)
    {
        StrykerRunRequest request = new(
            "/no/such/dotnet-stryker", VersionDirectory, [], RunDirectory, "/repo/src/Lib.Tests", "/repo", "medium", NuGetPackagesDirectory: null);

        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await StrykerRunner.RunAsync(request, TimeSpan.FromSeconds(seconds), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RunAsync_RejectsANullRequestAsync()
    {
        _ = await Assert.ThrowsAsync<ArgumentNullException>(
            async () => await StrykerRunner.RunAsync(null!, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
    }

    // The closed home folders of this host, or a skip where it has none (no ~/.cache, ~/.ssh, ~/.gnupg, no TMPDIR under
    // $HOME): a skip is not a pass.
    private static IReadOnlyList<string> RequireClosedHomeMounts()
    {
        IReadOnlyList<string> closed = BubblewrapArguments.ClosedHomeMounts();
        Assert.SkipWhen(closed.Count is 0, "this host has no ~/.cache, ~/.ssh, ~/.gnupg or TMPDIR under $HOME to close");
        return closed;
    }

    // #1485: each closed home folder gets its tmpfs after the seed (the tmpfs on /run) and right before the first bind, so the
    // repository and the run folders under one get a fresh mount point inside it.
    [Fact]
    public void Build_MountsTheHomeTmpfsAfterTheSeedAndRightBeforeTheFirstBind()
    {
        IReadOnlyList<string> closed = RequireClosedHomeMounts();
        List<string> arguments = BuildForMutate();

        int run = arguments.IndexOf("/run");
        int homeTmpfs = IndexOfTriple(arguments, "--ro-bind", "/repo", "/repo") - (2 * closed.Count);

        Assert.Equal("--tmpfs", arguments[run - 1], StringComparer.Ordinal);
        Assert.True(homeTmpfs > run, "the home tmpfs must follow the seed's tmpfs mounts");
        Assert.Equal(HomeTmpfsArguments.Each("--tmpfs"), arguments.Skip(homeTmpfs).Take(2 * closed.Count), StringComparer.Ordinal);
    }

    // #1485: each closed home folder is remounted read-only right after the last bind (the Stryker version folder) and
    // before the environment.
    [Fact]
    public void Build_RemountsTheHomeTmpfsReadOnlyRightAfterTheLastBind()
    {
        IReadOnlyList<string> closed = RequireClosedHomeMounts();
        List<string> arguments = BuildForMutate();

        int lastBind = IndexOfTriple(arguments, "--ro-bind", VersionDirectory, VersionDirectory);
        int afterLastBind = lastBind + 3;

        Assert.True(lastBind >= 0);
        Assert.Equal(HomeTmpfsArguments.Each("--remount-ro"), arguments.Skip(afterLastBind).Take(2 * closed.Count), StringComparer.Ordinal);
        Assert.Equal("--setenv", arguments[afterLastBind + (2 * closed.Count)], StringComparer.Ordinal);
    }

    // #1485: a bind that is a closed home folder, or contains one ($HOME), would mount the host's folder back over the tmpfs
    // and reopen its sockets: refused before bwrap starts, with the gate guard's text.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Build_RefusesABindThatIsOrContainsAClosedHomeFolder(bool contains)
    {
        string mount = RequireClosedHomeMounts()[0];
        string bind = contains ? Path.GetDirectoryName(mount)! : mount;

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(
            () => BubblewrapArguments.Build("/repo", "/repo", RunDirectory, "/repo", [(bind, bind)], ["cmd"]));

        Assert.Equal(HomeTmpfsArguments.BindRefusal(bind, mount), refusal.Message, StringComparer.Ordinal);
    }

    // #1485: a --chdir under the seed's tmpfs on /tmp that no bind mounts back would fail inside bwrap: refused before it
    // starts, naming the folder.
    [Fact]
    public void Build_RefusesAWorkingDirectoryUnderTmpThatNoBindMountsBack()
    {
        const string workingDirectory = "/tmp/sy11a-unbound/src";

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(
            () => BubblewrapArguments.Build("/repo", "/repo", RunDirectory, workingDirectory, [], ["cmd"]));

        Assert.Equal(HomeTmpfsArguments.WorkingDirectoryRefusal(workingDirectory, "/tmp"), refusal.Message, StringComparer.Ordinal);
    }
}
