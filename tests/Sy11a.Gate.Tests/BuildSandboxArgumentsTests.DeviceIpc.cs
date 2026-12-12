namespace Sy11a.Gate.Tests;

// #1474: through --dev-bind / / the host's /dev/shm (POSIX shared memory, named semaphores) and /dev/mqueue stayed writable in
// every sandbox; --unshare-ipc covers System V IPC, not those paths. The builder mounts a fresh tmpfs over /dev/shm and a fresh
// mqueue over /dev/mqueue, each only when the folder exists (bwrap would create a missing mount point through the writable
// seed), after the seed and the folders above $HOME. The seam (BuildSandboxArguments.DeviceIpcTmpfs) takes the two paths, so the rows drive a host with and without
// either folder. This file uses the seam the fix added, so it does not compile on the base commit (8147d6a44).
public sealed partial class BuildSandboxArgumentsTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void DeviceIpcTmpfs_MountsEachFolderOnlyWhenItExists(bool shmExists, bool mqueueExists)
    {
        using TempDirectory temp = new();
        string shm = temp.Combine("shm");
        string mqueue = temp.Combine("mqueue");
        if (shmExists)
        {
            _ = Directory.CreateDirectory(shm);
        }

        if (mqueueExists)
        {
            _ = Directory.CreateDirectory(mqueue);
        }

        IReadOnlyList<string> mounts = BuildSandboxArguments.DeviceIpcTmpfs(shm, mqueue);

        List<string> expected = [];
        if (shmExists)
        {
            expected.AddRange(["--tmpfs", shm]);
        }

        if (mqueueExists)
        {
            expected.AddRange(["--mqueue", mqueue]);
        }

        Assert.Equal(expected, mounts, StringComparer.Ordinal);
    }

    // On this host: the two mounts follow the folders above $HOME (HomeAncestorBinds, so no ancestor bind can mount the host's
    // /dev/shm back over them), or with no home (the probe) the seed itself, and come right before --proc; skipped where the
    // host has neither folder.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Build_TheDeviceIpcMounts_FollowTheAncestorBindsOrTheSeed(bool withHome)
    {
        Assert.SkipUnless(Directory.Exists("/dev/shm") || Directory.Exists("/dev/mqueue"), "this host has neither /dev/shm nor /dev/mqueue");
        using TempDirectory temp = new();
        (_, string home) = RealHomeTree(temp);
        BuildSandbox sandbox = withHome ? new([], [], Bubblewrap, new RestoreHome(home, [])) : new([], [], Bubblewrap);

        List<string> list = [.. BuildSandboxArguments.Build(sandbox, "/w", "dotnet", [])];

        string[] ancestors = withHome ? AncestorBlock(home) : [];
        string[] device = DeviceIpc();
        Assert.NotEmpty(device);
        string[] expected = ["--dev-bind", "/", "/", .. ancestors, .. device, "--proc"];
        Assert.Equal(expected, list.GetRange(list.IndexOf("--dev-bind"), expected.Length), StringComparer.Ordinal);
    }
}
