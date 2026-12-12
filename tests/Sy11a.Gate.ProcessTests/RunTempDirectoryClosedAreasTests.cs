using System.Runtime.Versioning;

namespace Sy11a.Gate.ProcessTests;

/// <summary>
/// #1422: the resolved TMPDIR must lie at or under the real /tmp or the real <c>$HOME</c> - the two areas where no concurrent
/// gate run's tree is open to this run's sandboxes. <see cref="RunTempDirectory.Resolve(string, string, string, out string)"/>
/// refuses any other place (a file system root included), compared by the RESOLVED path, not the spelling; since #1473 $HOME
/// itself is refused (a TMPDIR under $HOME is closed by a tmpfs, which over $HOME would hide the read-only $HOME), as spelled
/// or through a link, and a <c>HOME</c> that is unset or relative admits /tmp only. <see cref="ToolSandboxPlan.CreateRunDirectory(string, string)"/>
/// (sy11a-arch's run directory) goes through the same resolution and throws the refusal as a
/// <see cref="BuildSandboxException"/>. <c>HOME</c> and <c>TMPDIR</c> are process wide and are put back.
/// The rows point <c>HOME</c> at a folder <c>home</c> under the row's own temp root and use the sibling <c>outside</c> as the
/// place outside both areas. That sibling lies outside /tmp only when the test temp root does: this project runs unsandboxed
/// (large tier) with the host TMPDIR, which in local-ci and the nightly lies under the real $HOME (~/.cache/sy11a-ci/tmp,
/// ~/.cache/sy11a-nightly/tmp), so there the rows run. On a host whose TMPDIR is /tmp itself, every folder a test can create
/// lies under /tmp, which the gate admits, so the rows that need a place outside both areas are skipped there
/// (<see cref="RequireRootOutsideTmp"/>). On the base commit (38682a9a8) the refusal rows fail (nothing refused the place),
/// and so does the run-directory row through a link (the directory was created under the link's spelling); the other
/// acceptance rows pass there by design. On the #1473 base (8147d6a44) the $HOME refusal rows fail (TMPDIR equal to $HOME was
/// admitted).
/// </summary>
[Collection(ProcessStateGroup.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class RunTempDirectoryClosedAreasTests : IDisposable
{
    private const string OutsideWhat = "the repository";

    private const string Cite = "decision 0009";

    private const string Prefix = "sy11a-arch-1422-test-";

    private readonly ProcessStateScope _state = new("HOME", "TMPDIR");

    private readonly string _root = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-tmpdir-areas-").FullName);

    private readonly string _home;

    private readonly string _outside;

    public RunTempDirectoryClosedAreasTests()
    {
        _home = Dir("home");
        _outside = Dir("outside");
        Environment.SetEnvironmentVariable("HOME", _home);
    }

    public void Dispose()
    {
        _state.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;

    private string Link(string name, string target) => Directory.CreateSymbolicLink(Path.Combine(_root, name), target).FullName;

    // The rows below need a folder outside /tmp and outside the fake $HOME; the class summary says when there is none.
    private void RequireRootOutsideTmp()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "/tmp and $HOME are the Linux gate sandboxes' closed areas (decision 0009)");
        Assert.SkipWhen(
            _root.StartsWith(RealPath.Of("/tmp") + "/", StringComparison.Ordinal),
            "the test temp root lies under /tmp (TMPDIR=/tmp), so no folder a test can create lies outside both closed areas");
    }

    private static string? Resolve(string spelled, out string resolved) => RunTempDirectory.Resolve(spelled, OutsideWhat, Cite, out resolved);

    private static void AssertOutsideRefusal(string spelled, string resolved)
    {
        string? refusal = Resolve(spelled, out string resolvedTempDirectory);

        Assert.NotNull(refusal);
        Assert.StartsWith($"the temp directory {spelled} (TMPDIR) resolves to {resolved}, which lies neither at or under /tmp nor at or under $HOME;", refusal, StringComparison.Ordinal);
        Assert.EndsWith("set TMPDIR to /tmp or a folder under $HOME (decision 0009, #1422)", refusal, StringComparison.Ordinal);
        Assert.Empty(resolvedTempDirectory);
    }

    private static void AssertAdmitted(string spelled, string resolved)
    {
        Assert.Null(Resolve(spelled, out string resolvedTempDirectory));
        Assert.Equal(resolved, resolvedTempDirectory);
    }

    [Fact]
    public void ATempDirectoryOutsideTmpAndHome_IsRefusedNamingItAndTheIssue()
    {
        RequireRootOutsideTmp();

        AssertOutsideRefusal(_outside, _outside);
    }

    // A file system root covers every path; it lies under neither area.
    [Fact]
    public void ATempDirectoryThatIsTheFileSystemRoot_IsRefused()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "/tmp and $HOME are the Linux gate sandboxes' closed areas (decision 0009)");

        AssertOutsideRefusal("/", "/");
    }

    [Theory]
    [InlineData("tmp")]
    [InlineData("a/tmp")]
    public void ATempDirectoryThatLiesUnderHome_IsAdmitted(string below)
    {
        RequireRootOutsideTmp();
        string spelled = Dir("home", below);

        AssertAdmitted(spelled, spelled);
    }

    // #1473: TMPDIR equal to $HOME, as spelled (with or without a trailing separator) or through a link beside it, is refused
    // in full: the sandbox closes the run's TMPDIR under $HOME with a tmpfs, which here would hide the read-only $HOME. The
    // check runs before the areas, so it holds wherever the test temp root lies.
    [Theory]
    [InlineData("as spelled")]
    [InlineData("with a trailing separator")]
    [InlineData("through a link")]
    public void ATempDirectoryThatIsHome_IsRefusedNamingTheIssue(string spelling)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "/tmp and $HOME are the Linux gate sandboxes' closed areas (decision 0009)");
        string spelled = spelling switch
        {
            "as spelled" => _home,
            "with a trailing separator" => _home + "/",
            _ => Link("home-link", _home),
        };

        string? refusal = Resolve(spelled, out string resolvedTempDirectory);

        Assert.Equal(
            "TMPDIR equals $HOME; the sandbox closes the gate's TMPDIR with a tmpfs and would hide $HOME; set TMPDIR to a folder under $HOME or /tmp (decision 0009, #1473)",
            refusal);
        Assert.Empty(resolvedTempDirectory);
    }

    // #1473: sy11a-arch's run directory goes through the same refusal and creates nothing under $HOME.
    [Fact]
    public void CreateRunDirectory_UnderATempDirectoryThatIsHome_ThrowsTheRefusalAndCreatesNothing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "/tmp and $HOME are the Linux gate sandboxes' closed areas (decision 0009)");

        string refusal = RunDirectoryRefusal(_home);

        Assert.StartsWith("TMPDIR equals $HOME;", refusal, StringComparison.Ordinal);
        Assert.EndsWith("(decision 0009, #1473)", refusal, StringComparison.Ordinal);
    }

    // The same folder under the fake $HOME is admitted above; with no absolute HOME only /tmp is left to admit it.
    [Theory]
    [InlineData(null)]
    [InlineData("relative/home")]
    public void ATempDirectoryUnderHome_IsRefusedWhenHomeIsUnsetOrRelative(string? home)
    {
        RequireRootOutsideTmp();
        string spelled = Dir("home", "tmp");
        Environment.SetEnvironmentVariable("HOME", home);

        AssertOutsideRefusal(spelled, spelled);
    }

    // Spelled under $HOME, resolved outside both areas: the resolved place decides.
    [Fact]
    public void ALinkUnderHomeToAFolderOutsideBothAreas_IsRefusedNamingTheResolvedFolder()
    {
        RequireRootOutsideTmp();
        string link = Directory.CreateSymbolicLink(Path.Combine(_home, "tmp-link"), _outside).FullName;

        AssertOutsideRefusal(link, _outside);
    }

    // Spelled outside both areas, resolved under $HOME: admitted, with the resolved folder as the run's temp directory.
    [Fact]
    public void ALinkOutsideBothAreasIntoHome_IsAdmittedAsTheResolvedFolder()
    {
        RequireRootOutsideTmp();
        string real = Dir("home", "tmp");

        AssertAdmitted(Link("tmp-link", real), real);
    }

    [Fact]
    public void CreateRunDirectory_UnderATempDirectoryOutsideTmpAndHome_ThrowsTheRefusalAndCreatesNothing()
    {
        RequireRootOutsideTmp();

        string refusal = RunDirectoryRefusal(_outside);

        Assert.Contains($"(TMPDIR) resolves to {_outside}, which lies neither at or under /tmp nor at or under $HOME;", refusal, StringComparison.Ordinal);
        Assert.EndsWith("(decision 0009, #1422)", refusal, StringComparison.Ordinal);
    }

    // sy11a-arch's run directory with TMPDIR at `tempDirectory`: the BuildSandboxException's message, with nothing created in
    // `tempDirectory`.
    private static string RunDirectoryRefusal(string tempDirectory)
    {
        Environment.SetEnvironmentVariable("TMPDIR", tempDirectory);
        string message = Assert.Throws<BuildSandboxException>(() => ToolSandboxPlan.CreateRunDirectory(Prefix)).Message;
        Assert.Empty(Directory.EnumerateFileSystemEntries(tempDirectory));
        return message;
    }

    // TMPDIR is a link (beside $HOME) to a folder under $HOME: the run directory is made under the resolved folder, never
    // under the link's spelling. Admitted by $HOME, or by /tmp too when the test temp root lies there - the row holds either way.
    [Fact]
    public void CreateRunDirectory_UnderALinkIntoHome_CreatesAPrefixedDirectoryUnderTheResolvedFolder()
    {
        string real = Dir("home", "tmp");
        Environment.SetEnvironmentVariable("TMPDIR", Link("tmp-link", real));

        DirectoryInfo run = ToolSandboxPlan.CreateRunDirectory(Prefix);

        Assert.True(run.Exists);
        Assert.Equal(real, Path.GetDirectoryName(run.FullName));
        Assert.StartsWith(Prefix, run.Name, StringComparison.Ordinal);
    }
}
