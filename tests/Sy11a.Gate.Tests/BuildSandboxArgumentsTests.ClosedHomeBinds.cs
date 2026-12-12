namespace Sy11a.Gate.Tests;

// #1473, the PR #1484 review minors on the builder. Every bind comes after the tmpfs the sandbox puts over ~/.cache, ~/.ssh,
// ~/.gnupg and a closed root under $HOME, so a bind that lands on or over one of them (a writable ~/.cache, a read-only parent
// of $HOME, a throwaway, http-cache or echo destination, also through a link) would mount the host's folder back over the
// tmpfs: refused (minor 5); a bind UNDER one gets a fresh mount point in the tmpfs and stays. A read-only path that covers a
// writable root and lies under such a mount is not kept read-only by the $HOME bind, so it is refused with #1070's reason
// instead of skipped (minor 3); one elsewhere under $HOME is still skipped. A home spelled through a linked parent counts by
// its real path too: a closed root under the real home is remounted read-only, and one that contains the real home is refused
// (minor 2). On the base of the minors (5fa3cf96b) every row fails but the two controls.
public sealed partial class BuildSandboxArgumentsTests
{
    private static string BindOverClosedMountMessage(string bind, string mount)
        => $"sandbox bind {bind} is or contains {mount}, which the sandbox closes with a tmpfs under $HOME; the bind would mount the host's folder back over it and reopen the sockets and FIFOs the tmpfs closes; bind a folder under it instead (decision 0009, #1473)";

    // The plan with one bind on or over a closed home mount, in the place `shape` names, over the home <home> holding .cache and
    // t (the closed root of the "closed root" shape); answers the sandbox, the bind as the plan names it and the mount it covers.
    private static (BuildSandbox Sandbox, string Bind, string Mount) BindOverAClosedHomeMount(TempDirectory temp, string shape)
    {
        string home = HomeWith(temp, ".cache", "t");
        string cache = Path.Combine(home, ".cache");
        string source = Directory.CreateDirectory(temp.Combine("source")).FullName;
        ThrowawayBind overCache = new(source, cache);
        return shape switch
        {
            "writable" => (new BuildSandbox([], [cache], Bubblewrap, new RestoreHome(home, [])), cache, cache),
            "read-only parent of the home" => (new BuildSandbox([Path.GetDirectoryName(home)!], [], Bubblewrap, new RestoreHome(home, [])), Path.GetDirectoryName(home)!, cache),
            "throwaway destination" => (new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, [overCache])), cache, cache),
            "http-cache cover" => (new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, [], HttpCacheThrowaway: overCache)), cache, cache),
            "http-cache overlay" => (new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, [], HttpCacheOverlay: overCache)), cache, cache),
            "echo destination" => (new BuildSandbox([], [], Bubblewrap, new RestoreHome(home, []), ReadOnlyThrowawayBinds: [overCache]), cache, cache),
            "writable closed root" => (new BuildSandbox([], [Path.Combine(home, "t")], Bubblewrap, new RestoreHome(home, []), ClosedRoots: [Path.Combine(home, "t")]), Path.Combine(home, "t"), Path.Combine(home, "t")),
            _ => (new BuildSandbox([], [Directory.CreateSymbolicLink(temp.Combine("cache-link"), cache).FullName], Bubblewrap, new RestoreHome(home, [])), temp.Combine("cache-link"), cache),
        };
    }

    [Theory]
    [InlineData("writable")]
    [InlineData("read-only parent of the home")]
    [InlineData("throwaway destination")]
    [InlineData("http-cache cover")]
    [InlineData("http-cache overlay")]
    [InlineData("echo destination")]
    [InlineData("writable closed root")]
    [InlineData("writable through a link")]
    public void Build_ABindOnOrOverAClosedHomeMount_IsRefused(string shape)
    {
        using TempDirectory temp = new();
        (BuildSandbox sandbox, string bind, string mount) = BindOverAClosedHomeMount(temp, shape);

        string refusal = Refusal(sandbox);

        Assert.Equal(BindOverClosedMountMessage(bind, mount), refusal);
    }

    // The control: a writable root under ~/.cache (a checkout or run tree there) is bound after the folder's tmpfs, which gives
    // it a fresh mount point.
    [Fact]
    public void Build_AWritableRootUnderAClosedHomeMount_IsBoundAfterItsTmpfs()
    {
        using TempDirectory temp = new();
        string home = HomeWith(temp, ".cache");
        string repository = Directory.CreateDirectory(Path.Combine(home, ".cache", "repo")).FullName;

        List<string> list = [.. BuildSandboxArguments.Build(new BuildSandbox([], [repository], Bubblewrap, new RestoreHome(home, [])), "/w", "dotnet", [])];

        int tmpfs = Enumerable.Range(0, list.Count - 1).Single(index => list[index] is "--tmpfs" && list[index + 1] == Path.Combine(home, ".cache"));
        int bind = Enumerable.Range(0, list.Count - 2).Single(index => list[index] is "--bind" && list[index + 1] == repository && list[index + 2] == repository);
        Assert.True(tmpfs < bind, "the writable root under ~/.cache is bound before the folder's tmpfs.");
    }

    // A read-only path at <home>/<folder>/ck that covers the writable root <home>/<folder>/ck/repo: under ~/.cache or under the
    // closed root <home>/t it is hidden by a tmpfs, not kept read-only by the $HOME bind - refused naming the mount.
    [Theory]
    [InlineData(".cache")]
    [InlineData("t")]
    public void Build_ACoveringReadOnlyPathUnderAClosedHomeMount_IsRefusedWithTheCoveringReason(string folder)
    {
        using TempDirectory temp = new();
        string home = HomeWith(temp, ".cache", "t");
        string mount = Path.Combine(home, folder);
        string covering = Directory.CreateDirectory(Path.Combine(mount, "ck")).FullName;
        string writable = Directory.CreateDirectory(Path.Combine(covering, "repo")).FullName;
        IReadOnlyList<string>? closedRoots = folder is "t" ? [mount] : null;

        string refusal = Refusal(new BuildSandbox([home, covering], [writable], Bubblewrap, new RestoreHome(home, []), ClosedRoots: closedRoots));

        Assert.Equal(
            $"sandbox read-only path {covering} covers the writable root {writable} of the plan but lies under {mount}, which the sandbox closes with a tmpfs under $HOME, so the read-only $HOME bind does not cover it; dropping it would leave the trusted root unprotected, and the sandbox cannot keep the writable root writable under it (decision 0009, #1070, #1473)",
            refusal);
    }

    // The control: a covering read-only path elsewhere under $HOME (<home>/.nuget/packages over a writable root in it) is
    // still skipped - the $HOME bind keeps it read-only - though the home has a closed ~/.cache.
    [Fact]
    public void Build_ACoveringReadOnlyPathElsewhereUnderTheHome_IsStillSkipped()
    {
        using TempDirectory temp = new();
        string home = HomeWith(temp, ".cache");
        string packages = Directory.CreateDirectory(Path.Combine(home, ".nuget", "packages")).FullName;
        string writable = Directory.CreateDirectory(Path.Combine(packages, "repo")).FullName;

        List<string> list = [.. BuildSandboxArguments.Build(new BuildSandbox([home, packages], [writable], Bubblewrap, new RestoreHome(home, [])), "/w", "dotnet", [])];

        Assert.DoesNotContain(packages, list, StringComparer.Ordinal);
        Assert.Contains(writable, list, StringComparer.Ordinal);
    }

    // A home spelled through a linked parent (<root>/lnk -> <root>/r, the home <root>/lnk/home, as /home -> /var/home): the
    // closed root under its REAL path (<root>/r/home/t, as the resolved TMPDIR comes) is remounted read-only after the last bind.
    [Fact]
    public void Build_AClosedRootUnderTheRealPathOfALinkedHome_IsRemountedReadOnly()
    {
        using TempDirectory temp = new();
        (string spelled, string real) = LinkedHome(temp);
        string closed = Directory.CreateDirectory(Path.Combine(real, "t")).FullName;

        AssertClosedAndRemountedUnder(new BuildSandbox([], [], Bubblewrap, new RestoreHome(spelled, []), ClosedRoots: [closed]), closed, real);
    }

    // The same linked home: a closed root that contains its real path (<root>/r) is refused as covering $HOME.
    [Fact]
    public void Build_AClosedRootContainingTheRealPathOfALinkedHome_IsRefused()
    {
        using TempDirectory temp = new();
        (string spelled, string real) = LinkedHome(temp);
        string parent = Path.GetDirectoryName(real)!;

        Assert.Equal(
            $"sandbox closed run temp root {parent} is $HOME ({spelled}) or contains it; its tmpfs would hide the read-only $HOME (decision 0009, #1473)",
            RefusalWithHome(spelled, [parent]));
    }

    // <root>/r/home made real, <root>/lnk -> <root>/r; answers the home spelled through the link and its real path.
    private static (string Spelled, string Real) LinkedHome(TempDirectory temp)
    {
        string root = PathHelper.ResolveFinal(temp.Path) ?? throw new InvalidOperationException("the temp folder does not resolve");
        string real = Directory.CreateDirectory(Path.Combine(root, "r", "home")).FullName;
        _ = Directory.CreateSymbolicLink(Path.Combine(root, "lnk"), Path.Combine(root, "r"));
        return (Path.Combine(root, "lnk", "home"), real);
    }
}
