using System.Runtime.Versioning;

namespace Sy11a.Gate.Tests;

/// <summary>
/// #1510 (the Opus review's MAJOR): <see cref="GateToolDirectories.ToolPathFolder"/> works on the tool directory's real path, so
/// a link in the <c>--tool-path</c> layout (<c>&lt;path&gt;/.store</c>, <c>.store/&lt;id&gt;</c> or
/// <c>.store/&lt;id&gt;/&lt;ver&gt;</c> elsewhere) drops <c>.store</c> from it and would leave <c>&lt;path&gt;</c> and its shims
/// writable unseen. Two checks close it. The shape check: a real tool directory with the repeated
/// <c>&lt;id&gt;/&lt;ver&gt;/&lt;id&gt;/&lt;ver&gt;/tools/&lt;tfm&gt;/any</c> tail and no <c>.store</c> above it is refused, before
/// the closed-mount, run-temp and <c>$HOME</c> exemptions, and <see cref="GateToolDirectories.Store"/>,
/// <see cref="GateToolDirectories.InstalledStore"/> and <see cref="GateToolDirectories.ReadOnlyFolders"/> answer none for it.
/// The launcher check: a process path that is a gate shim (its file name a gate command, a <c> (deleted)</c> suffix stripped) in
/// a folder holding a <c>.store</c> entry (a dangling link counts) refuses a <c>.store</c> reached through a link, and a real
/// tool directory that does not lie in that store as spelled; a consistent layout answers what the plain layout answers. No
/// process path, a non-shim one (<c>dotnet</c>) and a shim in a folder without <c>.store</c> add no check. The rows build on
/// the real file system, Linux only; they run where the temp root lies under /tmp or /run too (the checks run before the
/// closed-mount exemption, and no row depends on its answer). Vacuity: every row fails on the parent of the production
/// commit at compile level (ToolPathFolder took no process path there); behaviourally the shape, store-answer and refusal
/// rows fail there too (it answered none for the linked layouts, and Store answered <c>&lt;root&gt;/sy11a.lint/1.2.3</c>, a
/// wrong store whose <c>sy11a.lint</c> ReadOnlyFolders bound), while the no-check and consistent rows guard what it already
/// did.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class GateToolDirectoriesToolPathLayoutLinkTests : IDisposable
{
    private const string Subject = "the restore sandbox";

    private const string Lint = "sy11a-lint";

    private const string OtherFolder = "another folder's store";

    private readonly TempDirectory _temp = new();

    // The temp root by its real path: the refusals name real paths.
    private readonly string _root;

    public GateToolDirectoriesToolPathLayoutLinkTests() => _root = PathHelper.ResolveFinal(_temp.Path) ?? _temp.Path;

    public void Dispose() => _temp.Dispose();

    // The rows that build on the real file system skip off Linux. They do not skip where the temp root lies under /tmp or /run
    // (the test sandbox's TMPDIR): the shape and launcher checks run before the closed-mount exemption, and no row depends on
    // what that exemption answers.
    private static void SkipUnlessLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the tool sandboxes are Linux only (decision 0009)");

    // The launcher folder `<root>/tp`, the `<path>` the rows' shims lie in.
    private string ToolPath => Path.Combine(_root, "tp");

    private string Store => Path.Combine(ToolPath, ".store");

    // The gate shim `name` in the launcher folder.
    private string ShimIn(string name = Lint) => Path.Combine(ToolPath, name);

    // The lint's tool directory `<folder>/sy11a.lint/1.2.3/sy11a.lint/1.2.3/tools/net10.0/any`: the repeated tail with no
    // `.store` above it.
    private static string RepeatedTailUnder(string folder) =>
        Path.Combine(folder, "sy11a.lint", "1.2.3", "sy11a.lint", "1.2.3", "tools", "net10.0", "any");

    private static IReadOnlyList<string> ToolPathOf(string tool, string? launcher) =>
        GateToolDirectoriesToolPathFolderTests.ToolPathOf(tool, launcher: launcher);

    // The shape refusal of the real tool directory `realTool`.
    private static string ShapeRefusal(string realTool) =>
        $"the gate's tool directory {realTool} has the global tool layout's <id>/<ver>/<id>/<ver> tail without .store above it, so a link in the layout carried it elsewhere; {Subject} cannot find the tool-path folder to keep the gate's launchers and store read-only (decision 0009, #1510)";

    // The refusal of the launcher folder's `.store`, reached as `reached`, beside `launcher`.
    private string StoreLinkRefusal(string launcher, string reached) =>
        $"the gate's store {Store} beside the launcher {launcher} is reached through a link ({reached}); {Subject} binds the tool-path folder {ToolPath} read-only by its spelling, which leaves the link's target writable, so it cannot keep the gate's tools read-only (decision 0009, #1510)";

    // The refusal of the real tool directory `realTool` outside the launcher folder's `.store` as spelled.
    private string ElsewhereRefusal(string realTool, string launcher) =>
        $"the gate's tool directory {realTool} does not lie in the store {Store} beside the launcher {launcher} as spelled (a link in the layout carried it elsewhere); {Subject} binds the tool-path folder {ToolPath} read-only by its spelling, which leaves the link's target writable, so it cannot keep the gate's tools read-only (decision 0009, #1510)";

    // `<root>/tp/.store` is a link to `<root>/elsewhere`, which holds the rest of the lint's layout: the tool directory spelled
    // through the link, and its real path (the repeated tail under `<root>/elsewhere`).
    private (string Spelled, string Real) ALinkedStoreDroppingItsName()
    {
        string elsewhere = Path.Combine(_root, "elsewhere");
        string real = Directory.CreateDirectory(RepeatedTailUnder(elsewhere)).FullName;
        _ = Directory.CreateDirectory(ToolPath);
        _ = Directory.CreateSymbolicLink(Store, elsewhere);
        return (GateToolDirectoriesToolPathFolderTests.LintIn(ToolPath), real);
    }

    // `<root>/tp/.store/<linked>` is a link to `<root>/elsewhere/x`, which holds the rest of the lint's layout: the tool
    // directory spelled through the link, and its real path (no repeated tail, so the shape check passes it).
    private (string Spelled, string Real) ALinkInTheStore(string linked)
    {
        string spelled = GateToolDirectoriesToolPathFolderTests.LintIn(ToolPath);
        string link = Path.Combine(Store, linked);
        string target = Path.Combine(_root, "elsewhere", "x");
        string real = Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(link, spelled))).FullName;
        _ = Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        _ = Directory.CreateSymbolicLink(link, target);
        return (spelled, real);
    }

    // The lint's tool directory in the real store of `<root>/other`, beside a real `.store` in the launcher folder: spelled
    // as it really is.
    private (string Spelled, string Real) InAnotherFoldersStore()
    {
        string tool = Directory.CreateDirectory(GateToolDirectoriesToolPathFolderTests.LintIn(Path.Combine(_root, "other"))).FullName;
        _ = Directory.CreateDirectory(Store);
        return (tool, tool);
    }

    // The shape check runs first: the repeated tail without `.store` is refused wherever it lies, under /tmp, in a run temp
    // root and under the read-only $HOME included (synthetic paths: they resolve as spelled).
    [Theory]
    [InlineData("/r/p")]
    [InlineData("/tmp/sy11a-tools")]
    [InlineData("/r/run-temp")]
    [InlineData("/r/home/.dotnet/tools")]
    public void TheRepeatedTailWithoutAStore_IsRefusedBeforeEveryExemption(string folder)
    {
        string tool = RepeatedTailUnder(folder);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => ToolPathOf(tool, launcher: null));

        Assert.Equal(ShapeRefusal(tool), refusal.Message, StringComparer.Ordinal);
    }

    // A linked `.store` that drops its name: refused by the shape, with or without a shim beside it; and the store answers
    // find no store there, so ReadOnlyFolders binds nothing of the wrong `<root>/elsewhere/sy11a.lint/1.2.3`.
    [Theory]
    [InlineData(null)]
    [InlineData(Lint)]
    public void ALinkedStoreDroppingItsName_IsRefusedByTheShape_AndHasNoStore(string? shim)
    {
        SkipUnlessLinux();
        (string spelled, string real) = ALinkedStoreDroppingItsName();

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => ToolPathOf(spelled, shim is null ? null : ShimIn(shim)));

        Assert.Equal(ShapeRefusal(real), refusal.Message, StringComparer.Ordinal);
        Assert.Null(GateToolDirectories.Store(real));
        Assert.Null(GateToolDirectories.InstalledStore(spelled));
        Assert.Empty(GateToolDirectories.ReadOnlyFolders(spelled, [], Subject));
    }

    // A `.store` beside a gate shim that is a link (to another layout's `.store`, or dangling): refused as a link, naming what
    // it reaches; a shim path with the " (deleted)" suffix of a replaced shim is checked the same.
    [Theory]
    [InlineData("real/.store", Lint)]
    [InlineData("nowhere", Lint)]
    [InlineData("real/.store", "sy11a-arch")]
    [InlineData("real/.store", Lint + " (deleted)")]
    public void ALinkedStoreBesideAGateShim_IsRefusedAsALink(string target, string shim)
    {
        SkipUnlessLinux();
        string tool = Directory.CreateDirectory(GateToolDirectoriesToolPathFolderTests.LintIn(Path.Combine(_root, "real"))).FullName;
        string reached = Path.Combine(_root, target);
        _ = Directory.CreateDirectory(ToolPath);
        _ = Directory.CreateSymbolicLink(Store, reached);
        string launcher = ShimIn(shim);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => ToolPathOf(tool, launcher));

        Assert.Equal(StoreLinkRefusal(launcher, reached), refusal.Message, StringComparer.Ordinal);
    }

    // A tool directory that does not lie in the store beside a gate shim as spelled, refused: a link at `.store/sy11a.lint`
    // or `.store/sy11a.lint/1.2.3` to elsewhere, or (OtherFolder) a tool directory in another folder's real store beside a
    // real `.store`, whose `<path>` is not the shim's folder.
    [Theory]
    [InlineData("sy11a.lint")]
    [InlineData("sy11a.lint/1.2.3")]
    [InlineData(OtherFolder)]
    public void AToolDirectoryOutsideTheStoreBesideAGateShim_IsRefusedAsElsewhere(string shape)
    {
        SkipUnlessLinux();
        (string spelled, string real) = shape is OtherFolder ? InAnotherFoldersStore() : ALinkInTheStore(shape);
        string launcher = ShimIn();

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => ToolPathOf(spelled, launcher));

        Assert.Equal(ElsewhereRefusal(real, launcher), refusal.Message, StringComparer.Ordinal);
    }

    // No launcher check: no process path, a non-shim one beside the store (dotnet running a local tool), or a gate shim in a
    // folder without `.store`. The link at `.store/sy11a.lint` then leaves a local-tool layout, which has no `<path>`.
    [Theory]
    [InlineData(null)]
    [InlineData("tp/dotnet")]
    [InlineData("bin/sy11a-lint")]
    public void WithoutAGateShimBesideTheStore_ALinkInTheStore_AnswersNone(string? relative)
    {
        SkipUnlessLinux();
        string spelled = ALinkInTheStore("sy11a.lint").Spelled;

        Assert.Empty(ToolPathOf(spelled, relative is null ? null : Path.Combine(_root, relative)));
    }

    // A consistent layout: a gate shim beside the real store its tool directory lies in passes the launcher check and answers
    // what the plain layout answers (its `<path>`; none where the temp root lies under /tmp, the closed-mount exemption).
    [Theory]
    [InlineData(Lint)]
    [InlineData("sy11a-opsec")]
    [InlineData(Lint + " (deleted)")]
    public void AGateShimBesideItsOwnStore_AnswersThePlainToolPath(string shim)
    {
        SkipUnlessLinux();
        string tool = Directory.CreateDirectory(GateToolDirectoriesToolPathFolderTests.LintIn(ToolPath)).FullName;

        IReadOnlyList<string> answer = ToolPathOf(tool, ShimIn(shim));

        Assert.Equal(ToolPathOf(tool, launcher: null), answer, StringComparer.Ordinal);
    }
}
