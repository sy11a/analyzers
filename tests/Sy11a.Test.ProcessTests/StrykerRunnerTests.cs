using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

// `StrykerRunner` with a fake executable script in place of Stryker (medium tier: no sandbox, the script runs directly), and
// `/bin/sh` in the small tier's real bwrap sandbox.
[SupportedOSPlatform("linux")]
public sealed class StrykerRunnerTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string WriteScript(string body)
    {
        string path = _temp.WriteFile("fake-stryker", "#!/bin/sh\n" + body);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private StrykerRunRequest RequestFor(string executable)
        => new(executable, _temp.Path, [], _temp.Path, _temp.Path, _temp.Path, "medium", NuGetPackagesDirectory: null);

    private static bool IsAlive(int processId)
    {
        string statPath = $"/proc/{processId.ToString(CultureInfo.InvariantCulture)}/stat";
        if (!File.Exists(statPath))
        {
            return false;
        }

        try
        {
            string stat = File.ReadAllText(statPath);
            ReadOnlySpan<char> afterName = stat.AsSpan(stat.LastIndexOf(')', StringComparison.Ordinal) + 1).TrimStart();
            return afterName.Length > 0 && afterName[0] is not 'Z';
        }
        catch (IOException)
        {
            return false;
        }
    }

    [Fact]
    public async Task RunAsync_WithoutABound_ReturnsTheExitCodeAndOutputOfAScriptThatTakesTwoSecondsAsync()
    {
        string executable = WriteScript("sleep 2\necho finished\nexit 0\n");
        Stopwatch stopwatch = Stopwatch.StartNew();

        StrykerRunResult result = await StrykerRunner.RunAsync(RequestFor(executable), hardTimeout: null, TestContext.Current.CancellationToken);

        Assert.True(stopwatch.Elapsed >= TimeSpan.FromSeconds(1.5), "the run must wait for the script, there is no bound");
        Assert.False(result.HardKilled);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("finished", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_WithoutABound_CancellingKillsTheProcessTreeAsync()
    {
        string pidFile = _temp.Combine("child.pid");
        string executable = WriteScript($"sleep 60 &\necho $! > \"{pidFile}\"\nwait\n");
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        int childId = 0;
        bool cancelledRunThrew = false;

        Task<StrykerRunResult> run = StrykerRunner.RunAsync(RequestFor(executable), hardTimeout: null, cancellation.Token);
        try
        {
            childId = await WaitForChildIdAsync(pidFile);
            Assert.True(IsAlive(childId), "the script's child must be running before the cancel");
        }
        finally
        {
            // Whatever happened above, the run is cancelled and awaited so sh and sleep never outlive the test.
            await cancellation.CancelAsync();
            try
            {
                _ = await run;
            }
            catch (OperationCanceledException)
            {
                cancelledRunThrew = true;
            }
        }

        Assert.True(cancelledRunThrew, "the cancelled run must throw OperationCanceledException");
        Assert.True(await GoneWithinAsync(childId, TimeSpan.FromSeconds(10)), "the child process must be gone after the cancel");
    }

    [Theory]
    [InlineData(true, "visible")]
    [InlineData(false, "hidden")]
    public async Task RunAsync_InTheSmallTier_SeesAPackagesFolderUnderTmpOnlyWhenItIsBoundAsync(bool bound, string expected)
    {
        // The sandbox hides /tmp (and /run, #1470), and TMPDIR may point elsewhere, so the folder is created under /tmp itself.
        string packages = Path.Combine("/tmp", "sy11a-test-" + Guid.NewGuid().ToString("N"), "packages");
        _ = Directory.CreateDirectory(packages);

        try
        {
            string output = await RunShellInTheSmallTierAsync($"if [ -d '{packages}' ]; then echo visible; else echo hidden; fi", bound ? packages : null);

            Assert.Equal(expected, output.Trim());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(packages)!, recursive: true);
        }
    }

    // #1470: the small tier's sandbox closes the host's /run with a tmpfs (`connect()` works on a read-only mount, so through
    // `--ro-bind / /` a test reached the Docker, libvirt, D-Bus and systemd-resolved sockets). Each row checks the host side
    // first and skips where the host has no such entry (a skip is not a pass).
    [Theory]
    [InlineData("/run/docker.sock")]
    [InlineData("/run/dbus/system_bus_socket")]
    [InlineData("/run/systemd/resolve/io.systemd.Resolve")]
    [InlineData("/run/libvirt")]
    public async Task RunAsync_InTheSmallTier_DoesNotSeeTheHostsEntryUnderRunAsync(string path)
    {
        Assert.SkipUnless(Path.Exists(path), path + " does not exist on this host");

        string output = await RunShellInTheSmallTierAsync($"if [ -e '{path}' ]; then echo present; else echo absent; fi", packages: null);

        Assert.Equal("absent", output.Trim());
    }

    // #1470: no host entry directly under /run is left in the sandbox; only the mount point bwrap creates for a bind under
    // /run (the temp directory, where TMPDIR lies under /run/user/<uid>) may appear, as a fresh directory of the tmpfs.
    [Fact]
    public async Task RunAsync_InTheSmallTier_SeesNoHostEntryDirectlyUnderRunAsync()
    {
        Assert.SkipUnless(Directory.Exists("/run"), "this host has no /run");
        string temp = Path.GetFullPath(_temp.Path);
        string? mountPoint = temp.StartsWith("/run/", StringComparison.Ordinal) ? temp["/run/".Length..].Split('/')[0] : null;
        HashSet<string> hostEntries =
        [
            with(StringComparer.Ordinal),
            .. Directory.EnumerateFileSystemEntries("/run").Select(entry => Path.GetFileName(entry)),
        ];
        if (mountPoint is not null)
        {
            _ = hostEntries.Remove(mountPoint);
        }

        Assert.SkipUnless(hostEntries.Count > 0, "this host has no entry under /run outside the temp directory's path");

        string output = await RunShellInTheSmallTierAsync("ls -A1 /run", packages: null);

        string[] seen = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.DoesNotContain(seen, entry => hostEntries.Contains(entry));
    }

    // Runs `/bin/sh -c script` as the small tier's Stryker (the real bwrap sandbox of BubblewrapArguments, `/usr` as the
    // read-only version directory), with the per-run and repository directories under the test's temp directory, asserts
    // that the script exited 0, and returns its output.
    private async Task<string> RunShellInTheSmallTierAsync(string script, string? packages)
    {
        string runDirectory = Directory.CreateDirectory(_temp.Combine("run")).FullName;
        string repository = Directory.CreateDirectory(_temp.Combine("repo")).FullName;
        StrykerRunRequest request = new("/bin/sh", "/usr", ["-c", script], runDirectory, repository, repository, "small", packages);
        StrykerRunResult result = await StrykerRunner.RunAsync(request, hardTimeout: null, TestContext.Current.CancellationToken);
        Assert.Equal(0, result.ExitCode);
        return result.Output;
    }

    private static async Task<int> WaitForChildIdAsync(string pidFile)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (File.Exists(pidFile) && int.TryParse((await File.ReadAllTextAsync(pidFile, TestContext.Current.CancellationToken)).Trim(), CultureInfo.InvariantCulture, out int id))
            {
                return id;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), TimeProvider.System, TestContext.Current.CancellationToken);
        }

        throw new InvalidOperationException("the fake Stryker did not report its child process id");
    }

    private static async Task<bool> GoneWithinAsync(int processId, TimeSpan limit)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < limit)
        {
            if (!IsAlive(processId))
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), TimeProvider.System, TestContext.Current.CancellationToken);
        }

        return !IsAlive(processId);
    }
}
