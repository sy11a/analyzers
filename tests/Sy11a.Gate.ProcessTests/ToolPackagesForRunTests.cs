using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1369 S3: <see cref="ToolPackages.ForRun"/>, the packages of one sandboxed sy11a-arch load. The host packages root (as
/// HostPackagesRoot resolved it) is judged and turned into its real path first - a root that was not resolved, is relative or
/// spelled with a <c>.</c>/<c>..</c> segment, cannot be resolved through its links or is a file system root is refused with
/// the exact text, and a refused root creates nothing; a root spelled through a link answers its real path (the plans then
/// refuse any spelling that is not its own, ToolHostPackagesRootPlanTests, as they refuse a root that is or contains
/// <c>$HOME</c> or a writable root) - then the run's own packages folder is created, 0700, under the resolved <c>TMPDIR</c>; a
/// <c>TMPDIR</c> that cannot hold it is the #1384 refusal naming the folder. <c>HOME</c> and <c>TMPDIR</c> are process wide and
/// are put back. Linux only (the platform the tool sandboxes run on, decision 0009). On the base commit <c>ForRun</c> does not
/// exist (the packages were the gate-owned <c>$XDG_CACHE_HOME/sy11a-arch/packages</c>): the class does not compile.
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class ToolPackagesForRunTests : IDisposable
{
    private const string Tag = ", which the restore and load sandboxes read as NuGet's fallback folder,";

    private const string Reference = "(decision 0009, #1369, #1425)";

    private const string Subject = "the restore and load sandboxes";

    private const string Prefix = "sy11a-arch-packages-";

    // Another tool's prefix (#1369 S4-1a): sy11a-test names its run folder by its own.
    private const string GivenPrefix = "sy11a-test-packages-";

    // ForRun's words for a root HostPackagesRoot did not resolve.
    private const string Unresolved = $"the host packages root{Tag} cannot be resolved: `dotnet nuget locals global-packages --list`, run outside the repository, named no folder (no dotnet host, a run that failed or timed out, or no global-packages line); {Subject} cannot keep the host's packages read-only {Reference}";

    private readonly ProcessStateScope _state = new("HOME", "TMPDIR");

    private readonly string _root = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-tool-packages-for-run-").FullName);

    public ToolPackagesForRunTests()
    {
        Environment.SetEnvironmentVariable("HOME", Folder("home"));
        Environment.SetEnvironmentVariable("TMPDIR", Folder(Path.Combine("home", "tmp")));
    }

    public void Dispose()
    {
        _state.Dispose();
        PlantedGit.RemoveQuietly(_root);
    }

    private string Temp => Path.Combine(_root, "home", "tmp");

    private string Folder(string relative) => Directory.CreateDirectory(Path.Combine(_root, relative)).FullName;

    private static void SkipUnlessLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the tool sandboxes are Linux only (decision 0009)");

    // A good root: the run folder is a fresh directory under the resolved TMPDIR, owner-only, empty, named by the prefix; the
    // host root is the given one (already its own real path). #1369 S4-1a: a prefix the caller gives names the folder (so a
    // stale folder says which tool left it), and without one the prefix is still the arch's sy11a-arch-packages-.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForRun_CreatesTheRunFolderOwnerOnlyUnderTheResolvedTempFolder(bool givenPrefix)
    {
        SkipUnlessLinux();
        string hostRoot = Folder("host-packages");

        ToolPackages packages = givenPrefix ? ToolPackages.ForRun(hostRoot, GivenPrefix) : ToolPackages.ForRun(hostRoot);

        Assert.Equal(hostRoot, packages.HostRoot, StringComparer.Ordinal);
        Assert.Equal(Temp, Path.GetDirectoryName(packages.RunFolder), StringComparer.Ordinal);
        Assert.StartsWith(givenPrefix ? GivenPrefix : Prefix, Path.GetFileName(packages.RunFolder), StringComparison.Ordinal);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(packages.RunFolder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(packages.RunFolder));
    }

    // Two runs never share a folder: each ForRun makes its own.
    [Fact]
    public void ForRun_GivesEachRunAFolderOfItsOwn()
    {
        SkipUnlessLinux();
        string hostRoot = Folder("host-packages");

        ToolPackages first = ToolPackages.ForRun(hostRoot);
        ToolPackages second = ToolPackages.ForRun(hostRoot);

        Assert.NotEqual(first.RunFolder, second.RunFolder, StringComparer.Ordinal);
        Assert.Equal(2, Directory.EnumerateDirectories(Temp, Prefix + "*").Count());
    }

    // A TMPDIR spelled through a link: the run folder goes under the folder it resolves to, never under the link's spelling,
    // so the plans' own-spelling check of the run folder passes.
    [Fact]
    public void ForRun_UnderALinkedTempFolder_CreatesTheRunFolderUnderTheResolvedOne()
    {
        SkipUnlessLinux();
        Environment.SetEnvironmentVariable("TMPDIR", Directory.CreateSymbolicLink(Path.Combine(_root, "tmp-link"), Temp).FullName);

        ToolPackages packages = ToolPackages.ForRun(Folder("host-packages"));

        Assert.Equal(Temp, Path.GetDirectoryName(packages.RunFolder), StringComparer.Ordinal);
    }

    // A host root spelled through a link answers its real path: the plans bind that one and refuse any other spelling.
    [Fact]
    public void ForRun_AnswersTheHostRootsRealPath()
    {
        SkipUnlessLinux();
        string real = Folder("host-packages");
        string link = Directory.CreateSymbolicLink(Path.Combine(_root, "host-link"), real).FullName;

        ToolPackages packages = ToolPackages.ForRun(link);

        Assert.Equal(real, packages.HostRoot, StringComparer.Ordinal);
    }

    // Every refusal of the host root, with the exact text; a refused root creates no run folder.
    [Theory]
    [InlineData("unresolved")]
    [InlineData("blank")]
    [InlineData("relative")]
    [InlineData("dot-dot")]
    [InlineData("loop")]
    [InlineData("root")]
    public void ARefusedHostRoot_IsRefusedWithTheExactText_AndCreatesNoRunFolder(string shape)
    {
        SkipUnlessLinux();
        (string? root, string expected) = Refusal(shape);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => ToolPackages.ForRun(root));

        Assert.Equal(expected, refusal.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Temp));
    }

    // The host root of a refusal row and ForRun's exact words for it.
    private (string? Root, string Expected) Refusal(string shape)
    {
        string dotDot = Path.Combine(_root, "a", "..", "host-packages");
        string loop = Path.Combine(_root, "loop");
        if (shape is "loop")
        {
            _ = Directory.CreateSymbolicLink(loop, loop);
        }

        return shape switch
        {
            "unresolved" => (null, Unresolved),
            "blank" => ("  ", Unresolved),
            "relative" => ("packages", Unclean("packages")),
            "dot-dot" => (dotDot, Unclean(dotDot)),
            "loop" => (loop, $"the host packages root {loop}{Tag} cannot be resolved to a real path ({PathHelper.UnresolvableReason}); {Subject} cannot keep the host's packages read-only {Reference}"),
            _ => ("/", $"the host packages root /{Tag} is a file system root; {Subject} cannot bind it read-only without closing the repository {Reference}"),
        };
    }

    private static string Unclean(string root)
        => $"the host packages root {root}{Tag} is not an absolute, clean path; {Subject} cannot tell which folder to keep read-only; point NUGET_PACKAGES or globalPackagesFolder at a folder reached without links {Reference}";

    // A TMPDIR that does not exist: the #1384 refusal naming the run's packages folder and what its absence stops.
    [Fact]
    public void AMissingTempFolder_IsRefusedNamingTheRunFolder()
    {
        SkipUnlessLinux();
        string missing = Path.Combine(_root, "home", "gone");
        Environment.SetEnvironmentVariable("TMPDIR", missing);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => ToolPackages.ForRun(Folder("host-packages")));

        Assert.Equal(
            $"the run's packages folder cannot be created in the temp folder {missing}: it does not exist or is not a directory; the restore sandbox has nowhere private to restore into (decision 0009, #1384)",
            refusal.Message);
        Assert.False(Directory.Exists(missing), "the refusal created the temp folder");
    }
}
