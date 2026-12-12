using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// The two <c>$HOME</c> guards of the restore sandbox, moved from the lint into the gate (#1369, <see cref="SandboxHomeGuards"/>):
/// ResolveHome refuses a <c>HOME</c> that is unset, relative, missing, a file system root or a link, or (#1456) one spelled
/// through a link in a folder the account can write or through two links, and RequireNotCoveringHome
/// refuses a writable root that is <c>$HOME</c>, contains it (also through a link), or cannot be resolved - each with the words
/// the lint's own ResolveHome (RestoreHomeBinds) and RequireNotCoveringHome (BuildSandboxPlan) printed before the move, pinned
/// here in full. <c>HOME</c> is process wide and is put back.
/// Gaps (#1456), branches of RequireNoRepointableLink no row reaches without a test hook in production code: a spelling that
/// resolves elsewhere WITHOUT a link (<c>links.Count is 0</c>) - the walk normalises the spelling the way the comparison does,
/// so on Linux only a link makes the two differ; and RequireOneLinkSpelling's refusals (the one link unreadable, gone, or its
/// target with the rest of the spelling not naming the real path) - with one link recorded, its target is the walk's own
/// reading of it, so they differ only when the link is repointed or removed between the walk and the second read (a race).
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class SandboxHomeGuardsTests : IDisposable
{
    private const string Subject = "the restore sandbox";

    private const string NotSet = "$HOME is not set or not an absolute path; the restore sandbox cannot make it read-only (decision 0009, #962)";

    // A 250-byte folder name: ten of them make about 2.5 KB, so two such runs in one real path exceed PATH_MAX (4096).
    private static readonly string _deepSegment = new('d', 250);

    private readonly ProcessStateScope _state = new("HOME");

    private readonly string _root = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-home-guards-").FullName);

    private readonly string _home;

    public SandboxHomeGuardsTests()
        => _home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_root);
    }

    // `folder` followed by ten _deepSegment folders.
    private static string DeepUnder(string folder) => Path.Combine([folder, .. Enumerable.Repeat(_deepSegment, 10)]);

    private static BuildSandboxException ResolveRefused() => Assert.Throws<BuildSandboxException>(() => SandboxHomeGuards.ResolveHome());

    // Sets HOME to `home` and answers ResolveHome's refusal.
    private static string RefusalOfHome(string home)
    {
        Environment.SetEnvironmentVariable("HOME", home);
        return ResolveRefused().Message;
    }

    // <root>/real holding a home folder; answers <root>/real.
    private string RealFolderHoldingAHome()
    {
        string real = Path.Combine(_root, "real");
        _ = Directory.CreateDirectory(Path.Combine(real, "home"));
        return real;
    }

    // The link <root>/<name> -> `target`; answers the link.
    private string LinkInRoot(string name, string target)
    {
        string link = Path.Combine(_root, name);
        _ = Directory.CreateSymbolicLink(link, target);
        return link;
    }

    // <root>/j -> <root>/a/<ten deep folders>, and the home <root>/j/<ten deep folders>/home, whose real path is longer than
    // PATH_MAX; answers the home and the folder to remove first, through the short spelling (the real path is too long to remove).
    private (string Home, string RemoveFirst) HomeWithALongRealPath()
    {
        string target = DeepUnder(Path.Combine(_root, "a"));
        _ = Directory.CreateDirectory(target);
        string link = LinkInRoot("j", target);
        string home = Path.Combine(DeepUnder(link), "home");
        _ = Directory.CreateDirectory(home);
        return (home, Path.Combine(link, _deepSegment));
    }

    // ---- ResolveHome

    [Fact]
    public void ResolveHome_AnswersTheHome()
    {
        Environment.SetEnvironmentVariable("HOME", _home);

        Assert.Equal(_home, SandboxHomeGuards.ResolveHome());
    }

    [Fact]
    public void ResolveHome_TrimsATrailingSeparator()
    {
        Environment.SetEnvironmentVariable("HOME", _home + Path.DirectorySeparatorChar);

        Assert.Equal(_home, SandboxHomeGuards.ResolveHome());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("relative/home")]
    public void ResolveHome_AHomeThatIsUnsetOrRelative_IsRefused(string? home)
    {
        Environment.SetEnvironmentVariable("HOME", home);

        Assert.Equal(NotSet, ResolveRefused().Message);
    }

    [Fact]
    public void ResolveHome_AHomeThatDoesNotExist_IsRefused()
    {
        string missing = Path.Combine(_root, "missing");
        Environment.SetEnvironmentVariable("HOME", missing);

        Assert.Equal($"$HOME ({missing}) does not exist; the restore sandbox cannot make it read-only (decision 0009, #962)", ResolveRefused().Message);
    }

    [Fact]
    public void ResolveHome_AHomeThatIsAFileSystemRoot_IsRefused()
    {
        Environment.SetEnvironmentVariable("HOME", "/");

        Assert.Equal("$HOME (/) is a file system root; the restore sandbox cannot make it read-only without making everything read-only (decision 0009, #1043)", ResolveRefused().Message);
    }

    [Fact]
    public void ResolveHome_AHomeThatIsALink_IsRefused()
    {
        string link = Path.Combine(_root, "home-link");
        _ = Directory.CreateSymbolicLink(link, _home);
        Environment.SetEnvironmentVariable("HOME", link);

        Assert.Equal($"$HOME ({link}) is a link; the restore sandbox cannot make it read-only (decision 0009, #962)", ResolveRefused().Message);
    }

    // ---- A link above $HOME in its spelling (#1456, RequireNoRepointableLink, reached through ResolveHome)

    // <root>/lnk -> <root>/real, HOME=<root>/lnk/home: the link lies in a folder the test's account owns, so sandboxed code could
    // repoint it and plant another $HOME for the next run.
    [Fact]
    public void ResolveHome_AHomeSpelledThroughALinkInAWritableFolder_IsRefused()
    {
        string link = LinkInRoot("lnk", RealFolderHoldingAHome());

        string refusal = RefusalOfHome(Path.Combine(link, "home"));

        Assert.Contains($"is spelled through the link {link}, which lies under ", refusal, StringComparison.Ordinal);
        Assert.Contains("#1456", refusal, StringComparison.Ordinal);
    }

    // <root>/l1 -> <root>/l2 -> <root>/real, HOME=<root>/l1/home: two links are refused, not judged. Both links lie in a writable
    // folder, so without the two-link check the writable-folder walk would refuse the run too; only the message tells them apart
    // here. The row with the first link in a root-owned folder (below) pins the two-link check on its own.
    [Fact]
    public void ResolveHome_AHomeSpelledThroughTwoLinks_IsRefused()
    {
        string second = LinkInRoot("l2", RealFolderHoldingAHome());
        string first = LinkInRoot("l1", second);

        string refusal = RefusalOfHome(Path.Combine(first, "home"));

        Assert.Contains($"is spelled through two links, {first} and then {second}", refusal, StringComparison.Ordinal);
    }

    // HOME=/proc/self/root<home>: the first link, /proc/self, lies in /proc, which the account can neither write nor own; the
    // second, /proc/<pid>/root (-> /), in the account's own /proc/<pid>. Without the two-link check the walk would pass the first
    // link and RequireOneLinkSpelling would refuse with its "a further link lies on the way" words, not these. Skipped where
    // /proc/self/root is not a link to / or /proc is writable by the account (root).
    [Fact]
    public void ResolveHome_AHomeSpelledThroughARootOwnedLinkAndThenASecondLink_IsRefusedAsTwoLinks()
    {
        const string Self = "/proc/self";
        const string SelfRoot = "/proc/self/root";
        Assert.SkipUnless(OperatingSystem.IsLinux() && new DirectoryInfo(SelfRoot).LinkTarget is "/", "/proc/self/root is not a link to / on this host");
        Assert.SkipWhen(RootUserAdvisory.EffectiveUserId() is 0, "the test runs as root, which can write /proc");
        string? pid = new DirectoryInfo(Self).LinkTarget;
        Assert.SkipWhen(pid is null, "/proc/self is not a link on this host");
        Assert.SkipWhen(WritableParentWalk.FirstWritableParent(Self, reason => reason) is not null, "the account can write or own a folder above /proc/self");
        string spelled = SelfRoot + _home;

        string refusal = RefusalOfHome(spelled);

        Assert.Equal(
            $"$HOME ({spelled}) is spelled through two links, {Self} and then /proc/{pid}/root; the gate vouches for one link above $HOME at most, since each could be repointed on its own; set HOME to its real path {_home} (decision 0009, #1456)",
            refusal);
    }

    // <root>/j -> <root>/a/<10 x 250-byte folders>, HOME=<root>/j/<10 x 250-byte folders>/home: the kernel opens the short
    // spelling, but the real path is longer than PATH_MAX, so the walk cannot resolve it and the run is refused, not passed.
    [Fact]
    public void ResolveHome_AHomeWhoseRealPathCannotBeResolved_IsRefused()
    {
        (string home, string removeFirst) = HomeWithALongRealPath();
        try
        {
            Assert.Equal(
                $"$HOME ({home}) cannot be checked for a link the sandboxed code could repoint ({PathHelper.UnresolvableReason}); the sandbox cannot vouch that no run moves it (decision 0009, #1456)",
                RefusalOfHome(home));
        }
        finally
        {
            Directory.Delete(removeFirst, recursive: true);
        }
    }

    // The control: a deeper spelling with no link on the way passes as spelled.
    [Fact]
    public void ResolveHome_ADeepHomeWithNoLinkOnTheWay_Passes()
    {
        string deep = Directory.CreateDirectory(Path.Combine(_root, "g", "p", "home")).FullName;
        Environment.SetEnvironmentVariable("HOME", deep);

        Assert.Equal(deep, SandboxHomeGuards.ResolveHome());
    }

    // The control: a link the host's root owns in a folder only root may write (/lib -> usr/lib, as on Fedora and Silverblue's
    // /home -> var/home) passes; skipped where the host has no such link or the test runs as root (root can write /).
    [Fact]
    public void ResolveHome_AHomeSpelledThroughARootOwnedLink_Passes()
    {
        const string Lib = "/lib";
        Assert.SkipUnless(OperatingSystem.IsLinux() && new DirectoryInfo(Lib).LinkTarget is not null, "/lib is not a link on this host");
        Assert.SkipWhen(RootUserAdvisory.EffectiveUserId() is 0, "the test runs as root, which can write /");
        string? home = Directory.EnumerateDirectories(Lib).FirstOrDefault(directory => new DirectoryInfo(directory).LinkTarget is null);
        Assert.SkipWhen(home is null, "/lib holds no directory that is not itself a link");
        Environment.SetEnvironmentVariable("HOME", home);

        Assert.Equal(home, SandboxHomeGuards.ResolveHome());
    }

    // ---- RequireNotCoveringHome

    private RestoreHome Home => new(_home, ThrowawayBinds: []);

    private static string Covering(string root, string what, string home)
        => $"sandbox writable root {root} ({what}) is $HOME ({home}) or contains it; {Subject} cannot keep $HOME read-only (decision 0009, #962)";

    [Fact]
    public void RequireNotCoveringHome_ARootUnderTheHomeOrBesideIt_Passes()
    {
        string under = Directory.CreateDirectory(Path.Combine(_home, "repo")).FullName;
        string sibling = Directory.CreateDirectory(Path.Combine(_root, "home2")).FullName;

        SandboxHomeGuards.RequireNotCoveringHome(under, "the repository", Home, Subject);
        SandboxHomeGuards.RequireNotCoveringHome(sibling, "the repository", Home, Subject);
    }

    // No home (the probe) and no root (failed trust) check nothing.
    [Fact]
    public void RequireNotCoveringHome_NoHomeOrNoRoot_ChecksNothing()
    {
        SandboxHomeGuards.RequireNotCoveringHome(_home, "the repository", home: null, Subject);
        SandboxHomeGuards.RequireNotCoveringHome(root: null, "the repository", Home, Subject);
        SandboxHomeGuards.RequireNotCoveringHome(string.Empty, "the repository", Home, Subject);
    }

    [Fact]
    public void RequireNotCoveringHome_TheHomeItself_IsRefused()
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => SandboxHomeGuards.RequireNotCoveringHome(_home, "the run directory", Home, Subject));

        Assert.Equal(Covering(_home, "the run directory", _home), refusal.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    public void RequireNotCoveringHome_AnAncestorOfTheHome_IsRefused(string suffix)
    {
        string root = _root + suffix;

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => SandboxHomeGuards.RequireNotCoveringHome(root, "the repository", Home, Subject));

        Assert.Equal(Covering(root, "the repository", _home), refusal.Message);
    }

    [Fact]
    public void RequireNotCoveringHome_ALinkToTheHome_IsRefused()
    {
        string link = Path.Combine(_root, "to-home");
        _ = Directory.CreateSymbolicLink(link, _home);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => SandboxHomeGuards.RequireNotCoveringHome(link, "the repository", Home, Subject));

        Assert.Equal(Covering(link, "the repository", _home), refusal.Message);
    }

    [Fact]
    public void RequireNotCoveringHome_ARootThatDoesNotResolve_IsRefusedNamingIt()
    {
        string loop = Path.Combine(_root, "loop");
        _ = Directory.CreateSymbolicLink(loop, loop);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => SandboxHomeGuards.RequireNotCoveringHome(loop, "the repository", Home, Subject));

        Assert.Equal(
            $"sandbox writable root {loop} (the repository) cannot be resolved to a real path ({PathHelper.UnresolvableReason}); {Subject} cannot prove $HOME stays read-only with the writable root {loop} (the repository) (decision 0009, #1043)",
            refusal.Message);
    }

    [Fact]
    public void RequireNotCoveringHome_AHomeThatDoesNotResolve_IsRefusedNamingIt()
    {
        string loop = Path.Combine(_root, "home-loop");
        _ = Directory.CreateSymbolicLink(loop, loop);
        string root = Directory.CreateDirectory(Path.Combine(_root, "repo")).FullName;

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => SandboxHomeGuards.RequireNotCoveringHome(root, "the repository", new RestoreHome(loop, ThrowawayBinds: []), Subject));

        Assert.Equal(
            $"$HOME ({loop}) cannot be resolved to a real path ({PathHelper.UnresolvableReason}); {Subject} cannot prove $HOME stays read-only with the writable root {root} (the repository) (decision 0009, #1043)",
            refusal.Message);
    }

    // The subject the refusal speaks for is the caller's.
    [Fact]
    public void RequireNotCoveringHome_NamesTheCallersSandbox()
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => SandboxHomeGuards.RequireNotCoveringHome(_home, "the repository", Home, "the build sandbox"));

        Assert.EndsWith("; the build sandbox cannot keep $HOME read-only (decision 0009, #962)", refusal.Message, StringComparison.Ordinal);
    }
}
