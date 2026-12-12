using System.Runtime.Versioning;
using Sy11a.Test.Cli;

namespace Sy11a.Test.ProcessTests;

/// <summary>
/// The empty Docker config directory of the docker preflight (#1219): a directory the preflight cannot create is its
/// SYT-PREFLIGHT problem with the reason, never an exception out of the gate, and a directory the probe's docker left
/// undeletable is a best-effort leak, not a failure of a preflight whose answer is decided. The docker is a stub in a
/// directory the ownership seam answers as root-owned. The PATH and TMPDIR are process wide and are put back.
/// </summary>
[Collection(EnvironmentCollection.Name)]
[SupportedOSPlatform("linux")]
public sealed class DockerPreflightConfigDirectoryTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    private readonly string? _hostPath = Environment.GetEnvironmentVariable("PATH");

    private readonly string? _hostTmpdir = Environment.GetEnvironmentVariable("TMPDIR");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Checkout => _temp.Combine("checkout");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PATH", _hostPath);
        Environment.SetEnvironmentVariable("TMPDIR", _hostTmpdir);
        _temp.Dispose();
    }

    // The checkout and a stub docker, first on the PATH, whose script is the row's own.
    private async Task ArrangeDockerAsync(string script)
    {
        _ = Directory.CreateDirectory(Path.Combine(Checkout, ".git"));
        string bin = Directory.CreateDirectory(_temp.Combine("trusted-bin")).FullName;
        string docker = Path.Combine(bin, "docker");
        await File.WriteAllTextAsync(docker, "#!/bin/sh\n" + script + "\nexit 0\n", Token);
        File.SetUnixFileMode(docker, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + _hostPath);
    }

    // 1. TMPDIR names a path under a regular file: the config directory cannot be created, and the preflight answers
    // its problem instead of throwing; the docker is never started.
    [Fact]
    public async Task ADockerConfigDirectoryThatCannotBeCreatedIsThePreflightProblemAsync()
    {
        string marker = _temp.Combine("docker-ran");
        await ArrangeDockerAsync(": > '" + marker + "'");
        string notADirectory = _temp.WriteFile("not-a-directory", "a file");
        Environment.SetEnvironmentVariable("TMPDIR", Path.Combine(notADirectory, "tmp") + Path.DirectorySeparatorChar);

        string? problem;
        OwnershipReadSeam.Set(_ => (Uid: 0u, Mode: 0u));
        try
        {
            problem = await PreflightChecks.DockerProblemAsync(Checkout, Token);
        }
        finally
        {
            OwnershipReadSeam.Reset();
            Environment.SetEnvironmentVariable("TMPDIR", _hostTmpdir);
        }

        Assert.NotNull(problem);
        Assert.Contains("could not create its empty Docker config directory", problem, StringComparison.Ordinal);
        Assert.False(File.Exists(marker), "the preflight started docker without its empty config directory");
    }

    // 2. The probe's docker leaves a directory inside the config directory that its owner cannot empty: the delete
    // fails, and the preflight still answers the probe's own result, reachable.
    [Fact]
    public async Task AConfigDirectoryTheProbeLeftUndeletableDoesNotFailThePreflightAsync()
    {
        string leftBehind = _temp.Combine("left-behind");
        await ArrangeDockerAsync(
            "mkdir \"$DOCKER_CONFIG/locked\" && : > \"$DOCKER_CONFIG/locked/f\" && chmod 500 \"$DOCKER_CONFIG/locked\""
            + " && printf '%s' \"$DOCKER_CONFIG\" > '" + leftBehind + "'");

        string? problem;
        OwnershipReadSeam.Set(_ => (Uid: 0u, Mode: 0u));
        try
        {
            problem = await PreflightChecks.DockerProblemAsync(Checkout, Token);
        }
        finally
        {
            OwnershipReadSeam.Reset();
            UnlockLeftBehind(leftBehind);
        }

        Assert.Null(problem);
    }

    // 3. The not-reachable answer names the Docker contexts the probe does not read (ruling 4 of the 2026-11-08
    // regroup): a daemon named only by a context needs its endpoint in DOCKER_HOST.
    [Fact]
    public void TheNotReachableMessageNamesTheDockerContextsThePreflightDoesNotRead()
    {
        Assert.Contains("DOCKER_CONTEXT", PreflightChecks.DockerNotReachableMessage, StringComparison.Ordinal);
        Assert.Contains("currentContext", PreflightChecks.DockerNotReachableMessage, StringComparison.Ordinal);
        Assert.Contains("DOCKER_HOST", PreflightChecks.DockerNotReachableMessage, StringComparison.Ordinal);
    }

    // The locked directory the stub made goes after the row: its mode back to the owner's, then the whole directory.
    private static void UnlockLeftBehind(string leftBehind)
    {
        if (!File.Exists(leftBehind))
        {
            return;
        }

        string config = File.ReadAllText(leftBehind);
        string locked = Path.Combine(config, "locked");
        if (!Directory.Exists(locked))
        {
            return;
        }

        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(config, recursive: true);
    }
}
