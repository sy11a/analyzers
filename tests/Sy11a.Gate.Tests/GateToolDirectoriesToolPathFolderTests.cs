using System.Runtime.Versioning;

namespace Sy11a.Gate.Tests;

/// <summary>
/// #1510, #1511: <see cref="GateToolDirectories.ToolPathFolder"/>, the <c>&lt;path&gt;</c> of a global or <c>--tool-path</c>
/// layout (<c>&lt;path&gt;/.store/&lt;id&gt;/&lt;ver&gt;/&lt;id&gt;/&lt;ver&gt;/tools/&lt;tfm&gt;/any</c>) the lint's and the arch
/// tool plans bind read-only as a whole, so the launcher shims there and a gate id absent from its <c>.store</c> stay read-only.
/// Answered for a layout outside <c>$HOME</c>, for one under <c>$HOME</c> inside a writable root of the plan, and for any with no
/// home; none for a local tool, a <c>bin/</c> build, a layout under the read-only <c>$HOME</c> (<c>~/.dotnet/tools</c>, and
/// <c>&lt;path&gt;</c> being <c>$HOME</c> itself), under /tmp, /run, a closed home folder or in a run temp root. Refused with the
/// exact text: a file system root, a <c>&lt;path&gt;</c> that is or contains <c>$HOME</c> or a writable root, and a
/// <c>&lt;path&gt;</c> reached through a link (an unresolvable tool directory below it keeps its spelling). Most rows use
/// synthetic paths that do not exist (they resolve as spelled); the link rows use the real file system, Linux only, and skip
/// where the temp root lies under /tmp or /run (a <c>&lt;path&gt;</c> there is exempt). Since m1 (#1511) a <c>&lt;path&gt;</c>
/// under <c>$HOME</c> that contains a writable root is refused before the read-only <c>$HOME</c> exempts it; under a closed
/// mount or in a run temp root it still answers none. The layout-link rows (#1510) are
/// <see cref="GateToolDirectoriesToolPathLayoutLinkTests"/>. Vacuity: every row fails on HEAD~1 of the first fix, where the
/// method does not exist (compile level); the m1 refusal rows also fail behaviourally on the parent of b15554c5f (the
/// read-only <c>$HOME</c> exempted them: none), and its closed-mount rows guard what it already did.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class GateToolDirectoriesToolPathFolderTests : IDisposable
{
    private const string Subject = "the restore sandbox";

    private const string Home = "/r/home";

    // The writable roots and the run temp roots of the rows that name none of their own.
    private static readonly string[] _writable = ["/r/repo", "/r/run"];

    private static readonly string?[] _runTempRoots = ["/r/run-temp", null];

    private readonly TempDirectory _temp = new();

    // The temp root by its real path: the link refusal names real paths.
    private readonly string _root;

    public GateToolDirectoriesToolPathFolderTests() => _root = PathHelper.ResolveFinal(_temp.Path) ?? _temp.Path;

    public void Dispose() => _temp.Dispose();

    // ToolPathFolder of `tool` started by `launcher` (none by default: the launcher check is not under test), over `writable`
    // (the class's by default), the class's run temp roots and `home`.
    internal static IReadOnlyList<string> ToolPathOf(string tool, IReadOnlyList<string>? writable = null, string? home = Home, string? launcher = null) =>
        GateToolDirectories.ToolPathFolder(tool, launcher, writable ?? _writable, _runTempRoots, home, Subject);

    // The lint's tool directory in the --tool-path layout under `toolPath`.
    internal static string LintIn(string toolPath) => GateToolDirectoriesTests.GlobalTool(toolPath, "sy11a.lint");

    // The refusal of a `<path>` that is or contains the class's home.
    private static string HomeRefusal(string toolPath) =>
        $"the gate's tool-path folder {toolPath} is or contains $HOME ({Home}); the restore sandbox cannot bind it read-only to keep the gate's launchers and store read-only without covering $HOME (decision 0009, #1510)";

    // The link rows build on the real file system, whose temp root `root` must not lie under /tmp or /run.
    internal static void SkipUnlessTheRootIsOpen(string root)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the tool sandboxes are Linux only (decision 0009)");
        bool closed = BuildSandboxArguments.TmpfsMounts.Any(mount => PathHelper.EqualsOrUnder(root, mount, StringComparison.Ordinal));
        Assert.SkipWhen(closed, "the temp root lies under /tmp or /run, which the sandbox closes; set TMPDIR elsewhere (local-ci does)");
    }

    // A layout outside $HOME: its `<path>`, whatever gate id the tool is and with or without a trailing separator.
    [Theory]
    [InlineData("sy11a.lint", "/r/opt/tools", "")]
    [InlineData("sy11a.arch", "/r/opt/tools", "/")]
    [InlineData("sy11a.opsec", "/r/p", "")]
    public void AGlobalLayoutOutsideTheHome_AnswersItsToolPath(string id, string toolPath, string trailing) =>
        Assert.Equal([toolPath], ToolPathOf(GateToolDirectoriesTests.GlobalTool(toolPath, id) + trailing), StringComparer.Ordinal);

    // No `<path>` to bind: a local tool, a bin/ build, an id that is not the gate's, a layout the read-only $HOME holds (in
    // ~/.dotnet/tools, elsewhere in $HOME, or `<path>` = $HOME), and one the sandbox closes or the run throws away.
    [Theory]
    [InlineData("/r/nuget/sy11a.lint/1.0.0/tools/net10.0/any")]
    [InlineData("/r/repo/src/Sy11a.Lint/bin/Debug/net10.0")]
    [InlineData("/r/p/.store/other.tool/1.0.0/other.tool/1.0.0/tools/net10.0/any")]
    [InlineData("/r/home/.dotnet/tools/.store/sy11a.lint/1.0.0/sy11a.lint/1.0.0/tools/net10.0/any")]
    [InlineData("/r/home/apps/.store/sy11a.lint/1.0.0/sy11a.lint/1.0.0/tools/net10.0/any")]
    [InlineData("/r/home/.store/sy11a.lint/1.0.0/sy11a.lint/1.0.0/tools/net10.0/any")]
    [InlineData("/tmp/sy11a-tools/.store/sy11a.lint/1.0.0/sy11a.lint/1.0.0/tools/net10.0/any")]
    [InlineData("/run/sy11a-tools/.store/sy11a.lint/1.0.0/sy11a.lint/1.0.0/tools/net10.0/any")]
    [InlineData("/r/run-temp/.store/sy11a.lint/1.0.0/sy11a.lint/1.0.0/tools/net10.0/any")]
    [InlineData("/r/run-temp/t/.store/sy11a.lint/1.0.0/sy11a.lint/1.0.0/tools/net10.0/any")]
    public void ALayoutWithNothingToBind_AnswersNone(string tool) => Assert.Empty(ToolPathOf(tool));

    // A `<path>` under $HOME inside a writable root of the plan (a repository's .tools): the read-only $HOME bind does not hold
    // it, so it is answered.
    [Fact]
    public void AToolPathInsideAWritableRootUnderTheHome_IsAnswered() =>
        Assert.Equal(["/r/home/repo/.tools"], ToolPathOf(LintIn("/r/home/repo/.tools"), ["/r/home/repo"]), StringComparer.Ordinal);

    // With no home (the probe, the decision-time plan) nothing holds a `<path>`: one in the home folder is answered.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void WithNoHome_AToolPathInTheHomeFolder_IsAnswered(string? home) =>
        Assert.Equal(["/r/home/.dotnet/tools"], ToolPathOf(LintIn("/r/home/.dotnet/tools"), home: home), StringComparer.Ordinal);

    // `/.store/...`: the `<path>` is the file system root, whose read-only bind would close the repository.
    [Fact]
    public void AFileSystemRootToolPath_IsRefused()
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => ToolPathOf(LintIn("/")));

        Assert.Equal(
            "the gate's tool-path folder / is a file system root; the restore sandbox cannot bind it read-only to keep the gate's launchers and store read-only without closing the repository (decision 0009, #1510)",
            refusal.Message,
            StringComparer.Ordinal);
    }

    // A `<path>` above $HOME, and $HOME itself where a writable root reaches it (a writable home root at $HOME).
    [Theory]
    [InlineData("/r", "/r/repo")]
    [InlineData("/r/home", "/r/home")]
    public void AToolPathThatIsOrContainsTheHome_IsRefused(string toolPath, string writable)
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => ToolPathOf(LintIn(toolPath), [writable]));

        Assert.Equal(HomeRefusal(toolPath), refusal.Message, StringComparer.Ordinal);
    }

    // A `<path>` that is a writable root or holds one (a tool path above the repository). m1 (#1511): under $HOME too, where
    // a writable root of the plan lies inside it (a writable ~/.dotnet/tools/.store, a repository in a home tool path): it is
    // refused before the read-only $HOME bind would hold it, since that bind cannot keep the writable root's tools read-only
    // and the `<path>` bind would close the root.
    [Theory]
    [InlineData("/r/work", "/r/work/repo")]
    [InlineData("/r/work", "/r/work")]
    [InlineData("/r/home/.dotnet/tools", "/r/home/.dotnet/tools/.store")]
    [InlineData("/r/home/apps", "/r/home/apps/repo")]
    public void AToolPathThatIsOrContainsAWritableRoot_IsRefused(string toolPath, string writable)
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => ToolPathOf(LintIn(toolPath), ["/r/repo", writable]));

        Assert.Equal(GateToolDirectoriesTests.CoveringRefusal(toolPath, writable), refusal.Message, StringComparer.Ordinal);
    }

    // m1 (#1511): the same shape under a closed mount (/tmp) or in a run temp root answers none, as before: nothing there
    // reaches the host's tree, so there is nothing to refuse.
    [Theory]
    [InlineData("/tmp/sy11a-tools")]
    [InlineData("/r/run-temp/t")]
    public void AToolPathThatContainsAWritableRoot_UnderAClosedMountOrARunTempRoot_AnswersNone(string toolPath) =>
        Assert.Empty(ToolPathOf(LintIn(toolPath), ["/r/repo", toolPath + "/.store"]));

    // A tool directory spelled through a linked `<path>` that resolves: the `<path>` is answered by its real path.
    [Fact]
    public void ALinkedSpellingThatResolves_AnswersTheRealToolPath()
    {
        SkipUnlessTheRootIsOpen(_root);
        string real = Path.Combine(_root, "real");
        _ = Directory.CreateDirectory(LintIn(real));
        string linked = Path.Combine(_root, "linked");
        _ = Directory.CreateSymbolicLink(linked, real);

        Assert.Equal([real], ToolPathOf(LintIn(linked)), StringComparer.Ordinal);
    }

    // A tool directory that cannot be resolved (a link cycle at `.store/sy11a.lint`) keeps its spelling, so its `<path>` is a
    // linked spelling: refused as a link, naming what the link reaches.
    [Fact]
    public void ALinkedToolPathOverAnUnresolvableToolDirectory_IsRefusedAsALink()
    {
        SkipUnlessTheRootIsOpen(_root);
        (string real, string linked) = ToolPathLinkLayouts.OverAnUnresolvableToolDirectory(_root);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => ToolPathOf(LintIn(linked)));

        Assert.Equal(GateToolDirectoriesTests.LinkRefusal(linked, real), refusal.Message, StringComparer.Ordinal);
    }
}
