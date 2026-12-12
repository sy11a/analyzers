using System.Runtime.Versioning;

namespace Sy11a.Gate.Tests;

/// <summary>
/// #1513: <see cref="GateToolDirectories.LocalStoreFolder"/>, the <c>&lt;store&gt;</c> of a local layout
/// (<c>&lt;store&gt;/&lt;id&gt;/&lt;ver&gt;/tools/&lt;tfm&gt;/any</c>, by its real path) the lint's and the arch tool plans bind
/// read-only as a whole when it is not the plan's own store (the lint's packages root, the arch plan's host root), so a gate id
/// absent from it cannot be created through <c>--dev-bind / /</c>. Answered for a store outside <c>$HOME</c>, for one under
/// <c>$HOME</c> inside a writable root of the plan, for any with no home, and for one whose own store is missing, empty or not
/// fully qualified. None for the plan's own store (by spelling, with a trailing separator, or through a link either way), a
/// <c>bin/</c> build, an id that is not the gate's, a global or <c>--tool-path</c> layout (ToolPathFolder's) and its linked
/// repeated tail, a store the read-only <c>$HOME</c> holds (<c>$HOME</c> itself included), and one under /tmp, /run or in a run
/// temp root. Refused with the exact text: a store that is or contains <c>$HOME</c> (where <c>$HOME</c> does not hold it), one that
/// is or contains a writable root (under <c>$HOME</c> too, as ToolPathFolder's m1), and one reached through a link (an
/// unresolvable tool directory keeps its spelling). A file system root cannot be a local store: the layout needs a folder above
/// <c>&lt;id&gt;</c>, so <c>/&lt;id&gt;/...</c> answers none. The follow-up review's m-a, m-b on #1510: a global layout launched as
/// <c>dotnet &lt;dll&gt;</c> (no launcher check) whose <c>.store/&lt;id&gt;</c> or <c>.store/&lt;id&gt;/&lt;ver&gt;</c> is a link to
/// a folder that does not repeat the names reads as a local layout (whose store is refused as unknown since 531e050d4, below);
/// ToolPathFolder answers no tool-path folder for it. Most rows use synthetic paths that do not exist (they resolve as spelled); the link rows use the real
/// file system, Linux only, and skip where the temp root lies under /tmp or /run (a store there is exempt). Vacuity: every row
/// fails on the fix's parent (c7ee5b99b), where the method does not exist (compile level).
/// The known-root fix (531e050d4, the follow-up review's m-a, m-b): a local store must be the own store or one of the known
/// roots the caller passes (HostPackagesRoot.KnownRoots: NUGET_PACKAGES, <c>&lt;home&gt;/.nuget/packages</c>), compared by real
/// path; any other is refused before the rest is judged, naming the known roots. The rows above pass their store as known (the
/// default of StoreOf), except the m-a rows, which are refused now; the writable-root and link refusals speak in the local
/// store's words. Its rows fail on 71fe48d49, where LocalStoreFolder took no known roots (compile level) and refused none.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class GateToolDirectoriesLocalStoreFolderTests : IDisposable
{
    private const string Subject = "the restore sandbox";

    private const string Home = "/r/home";

    private const string OwnStore = "/r/nuget";

    // The writable roots and the run temp roots of the rows that name none of their own.
    private static readonly string[] _writable = ["/r/repo", "/r/run"];

    private static readonly string?[] _runTempRoots = ["/r/run-temp", null];

    private readonly TempDirectory _temp = new();

    // The temp root by its real path: the answers and the link refusal name real paths.
    private readonly string _root;

    public GateToolDirectoriesLocalStoreFolderTests() => _root = PathHelper.ResolveFinal(_temp.Path) ?? _temp.Path;

    public void Dispose() => _temp.Dispose();

    // LocalStoreFolder of `tool` with the plan's own store `ownStore` (the class's by default) and the known roots `known`
    // (by default the store of `tool`'s layout as spelled, so the rows that are not about the known roots find their store
    // known; 531e050d4), over `writable` (the class's by default), the class's run temp roots and `home`.
    private static IReadOnlyList<string> StoreOf(string tool, string? ownStore = OwnStore, IReadOnlyList<string>? writable = null, string? home = Home, IReadOnlyList<string?>? known = null) =>
        GateToolDirectories.LocalStoreFolder(tool, ownStore, known ?? [SpelledStore(tool)], writable ?? _writable, _runTempRoots, home, Subject);

    // The folder five levels above `tool` (a local layout's `<store>`, as spelled), or null above the file system root.
    private static string? SpelledStore(string tool)
    {
        string? folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(tool));
        for (int level = 0; level < 5 && folder is not null; level++)
        {
            folder = Path.GetDirectoryName(folder);
        }

        return folder;
    }

    // The known roots of a row, `|`-separated; `<null>` stands for a null entry (no NUGET_PACKAGES), an empty text for none.
    private static string?[] KnownRoots(string joined) =>
        joined.Length is 0 ? [] : [.. joined.Split('|').Select(root => root is "<null>" ? null : root)];

    // The refusal of the store `store`, which is none of the known roots `named` (their real paths, or "none").
    private static string UnknownRefusal(string store, string named) =>
        $"the gate's local tool store {store} is not a NuGet packages root the run knows (the known roots: {named}); a global or --tool-path layout launched as dotnet <dll> through a link at .store reads as a local one, so the restore sandbox cannot tell where the gate's launchers and store lie to keep them read-only; restore the tool into one of the known roots, or run the gate with NUGET_PACKAGES set to that store (decision 0009, #1513)";

    // The refusal of a store that is or contains the writable root `writable`, in the local store's words (531e050d4).
    private static string CoveringRefusal(string store, string writable) =>
        $"the gate's local tool store {store} is or contains the writable root {writable}; the restore sandbox cannot keep the gate's tool folders in it read-only without closing that root (decision 0009, #1513)";

    // The local tool directory of `id` in `store`.
    private static string LocalTool(string store, string id = "sy11a.lint") => Path.Combine(store, id, "1.2.3", "tools", "net10.0", "any");

    // The refusal of a store that is or contains the class's home.
    private static string HomeRefusal(string store) =>
        $"the gate's local tool store {store} is or contains $HOME ({Home}); the restore sandbox cannot bind it read-only to keep the gate's tool folders in it read-only without covering $HOME (decision 0009, #1513)";

    // A local layout outside $HOME whose store is not the plan's own: its store, whatever gate id the tool is and with or
    // without a trailing separator.
    [Theory]
    [InlineData("sy11a.lint", "/r/opt/store", "")]
    [InlineData("sy11a.arch", "/r/opt/store", "/")]
    [InlineData("sy11a.opsec", "/r/s", "")]
    public void ALocalLayoutOutsideTheHome_AnswersItsStore(string id, string store, string trailing) =>
        Assert.Equal([store], StoreOf(LocalTool(store, id) + trailing), StringComparer.Ordinal);

    // An own store that is missing, empty or not fully qualified matches nothing: the store is answered (fail closed), even
    // where the relative own store reads like it.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("r/opt/store")]
    public void WithNoUsableOwnStore_TheStoreIsAnswered(string? ownStore) =>
        Assert.Equal(["/r/opt/store"], StoreOf(LocalTool("/r/opt/store"), ownStore), StringComparer.Ordinal);

    // No store to bind: the plan's own store (as spelled, and with a trailing separator), a bin/ build, an id that is not the
    // gate's, a global layout (ToolPathFolder's), `/<id>/...` (no folder above the id), a store the
    // read-only $HOME holds (in it, or $HOME itself), and one the sandbox closes or the run throws away.
    [Theory]
    [InlineData("/r/nuget/sy11a.lint/1.0.0/tools/net10.0/any", OwnStore)]
    [InlineData("/r/nuget/sy11a.arch/1.0.0/tools/net10.0/any", "/r/nuget/")]
    [InlineData("/r/repo/src/Sy11a.Lint/bin/Debug/net10.0", "/r/other")]
    [InlineData("/r/s/other.tool/1.0.0/tools/net10.0/any", "/r/other")]
    [InlineData("/r/p/.store/sy11a.lint/1.0.0/sy11a.lint/1.0.0/tools/net10.0/any", "/r/other")]
    [InlineData("/sy11a.lint/1.0.0/tools/net10.0/any", "/r/other")]
    [InlineData("/r/home/.nuget/other/sy11a.lint/1.0.0/tools/net10.0/any", OwnStore)]
    [InlineData("/r/home/sy11a.lint/1.0.0/tools/net10.0/any", OwnStore)]
    [InlineData("/tmp/sy11a-store/sy11a.lint/1.0.0/tools/net10.0/any", OwnStore)]
    [InlineData("/run/sy11a-store/sy11a.lint/1.0.0/tools/net10.0/any", OwnStore)]
    [InlineData("/r/run-temp/sy11a.lint/1.0.0/tools/net10.0/any", OwnStore)]
    [InlineData("/r/run-temp/t/sy11a.lint/1.0.0/tools/net10.0/any", OwnStore)]
    public void ALayoutWithNothingToBind_AnswersNone(string tool, string ownStore) => Assert.Empty(StoreOf(tool, ownStore));

    // The review's minor 3 (#1513): a repeated `<id>/<ver>/<id>/<ver>` tail with no `.store` above it (a global layout a link
    // carried elsewhere) is refused by LocalStoreFolder itself, as ToolPathFolder refuses it, not answered none and left to the
    // caller's order. Vacuity: answered none before the shape check (on f502f74e9's parent).
    [Fact]
    public void ARepeatedTailWithoutAStore_IsRefusedByLocalStoreFolderItself()
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => StoreOf("/r/p/sy11a.lint/1.0.0/sy11a.lint/1.0.0/tools/net10.0/any", "/r/other"));

        Assert.Contains("tail without .store above it", refusal.Message, StringComparison.Ordinal);
    }

    // A store under $HOME inside a writable root of the plan (a repository's tool store): the read-only $HOME bind does not
    // hold it, so it is answered.
    [Fact]
    public void AStoreInsideAWritableRootUnderTheHome_IsAnswered() =>
        Assert.Equal(["/r/home/repo/.local-tools"], StoreOf(LocalTool("/r/home/repo/.local-tools"), writable: ["/r/home/repo"]), StringComparer.Ordinal);

    // With no home (the probe, the decision-time plan) nothing holds a store: one in the home folder is answered.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void WithNoHome_AStoreInTheHomeFolder_IsAnswered(string? home) =>
        Assert.Equal(["/r/home/.nuget/other"], StoreOf(LocalTool("/r/home/.nuget/other"), home: home), StringComparer.Ordinal);

    // A store above $HOME, and $HOME itself where a writable root reaches it (a writable home root at $HOME), in the local
    // store's words.
    [Theory]
    [InlineData("/r", "/r/repo")]
    [InlineData("/r/home", "/r/home")]
    public void AStoreThatIsOrContainsTheHome_IsRefused(string store, string writable)
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => StoreOf(LocalTool(store), writable: [writable]));

        Assert.Equal(HomeRefusal(store), refusal.Message, StringComparer.Ordinal);
    }

    // A store that is a writable root or holds one (a store above the repository), and under $HOME too where a writable root of
    // the plan lies inside it: refused before the read-only $HOME bind would hold it, as ToolPathFolder's m1 (#1511).
    [Theory]
    [InlineData("/r/work", "/r/work/repo")]
    [InlineData("/r/work", "/r/work")]
    [InlineData("/r/home/apps", "/r/home/apps/repo")]
    public void AStoreThatIsOrContainsAWritableRoot_IsRefused(string store, string writable)
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => StoreOf(LocalTool(store), writable: ["/r/repo", writable]));

        Assert.Equal(CoveringRefusal(store, writable), refusal.Message, StringComparer.Ordinal);
    }

    // The same shape under a closed mount (/tmp) or in a run temp root answers none: nothing there reaches the host's tree.
    [Theory]
    [InlineData("/tmp/sy11a-store")]
    [InlineData("/r/run-temp/t")]
    public void AStoreThatContainsAWritableRoot_UnderAClosedMountOrARunTempRoot_AnswersNone(string store) =>
        Assert.Empty(StoreOf(LocalTool(store), writable: ["/r/repo", store + "/repo"]));

    // A tool directory spelled through a linked store that resolves: the store is answered by its real path.
    [Fact]
    public void ALinkedSpellingThatResolves_AnswersTheRealStore()
    {
        GateToolDirectoriesToolPathFolderTests.SkipUnlessTheRootIsOpen(_root);
        (string real, string linked) = ALinkedStore();

        Assert.Equal([real], StoreOf(LocalTool(linked)), StringComparer.Ordinal);
    }

    // The plan's own store through a link, either way round (the own store spelled through the link, or the tool directory):
    // compared by real path, it is the same store, so none.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheOwnStoreThroughALink_AnswersNone(bool ownStoreLinked)
    {
        GateToolDirectoriesToolPathFolderTests.SkipUnlessTheRootIsOpen(_root);
        (string real, string linked) = ALinkedStore();

        Assert.Empty(ownStoreLinked ? StoreOf(LocalTool(real), linked) : StoreOf(LocalTool(linked), real));
    }

    // A tool directory that cannot be resolved (its store a link cycle) keeps its spelling, so the store is a linked spelling:
    // refused as a link, naming why it does not resolve, in the local store's words (531e050d4). The known root is that
    // spelling (it does not resolve either), so the known-root check passes first.
    [Fact]
    public void AnUnresolvableStore_IsRefusedAsALink()
    {
        GateToolDirectoriesToolPathFolderTests.SkipUnlessTheRootIsOpen(_root);
        string cycle = Path.Combine(_root, "cycle");
        _ = Directory.CreateSymbolicLink(cycle, cycle);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => StoreOf(LocalTool(cycle)));

        Assert.Equal(
            $"the gate's local tool store {cycle} is reached through a link (unresolvable: {PathHelper.UnresolvableReason}); the restore sandbox binds it read-only by its spelling, which the link could carry elsewhere, so it cannot keep the gate's tool folders in it read-only (decision 0009, #1513)",
            refusal.Message,
            StringComparer.Ordinal);
    }

    // m-a, m-b (#1510's follow-up review): a --tool-path layout `<root>/tools` launched as `dotnet <dll>` whose `.store/sy11a.lint`
    // (or `.store/sy11a.lint/1.2.3`) is a link to `<root>/elsewhere/x`, a folder that does not repeat the names: the real tool
    // directory has the local layout, and its store (`<root>/elsewhere/x/1.2.3`, or `<root>/elsewhere/x`) is none of the known
    // roots a run passes (its packages root, no NUGET_PACKAGES, ~/.nuget/packages), so it is refused (531e050d4); ToolPathFolder,
    // with no launcher check for `dotnet`, answers no tool-path folder.
    [Theory]
    [InlineData(".store/sy11a.lint", "1.2.3/sy11a.lint/1.2.3/tools/net10.0/any", "x/1.2.3")]
    [InlineData(".store/sy11a.lint/1.2.3", "sy11a.lint/1.2.3/tools/net10.0/any", "x")]
    public void AGlobalLayoutLinkedOutOfItsNames_LaunchedByDotnet_IsRefusedAsAnUnknownStore(string linkedPart, string rest, string store)
    {
        GateToolDirectoriesToolPathFolderTests.SkipUnlessTheRootIsOpen(_root);
        string toolPath = Path.Combine(_root, "tools");
        string link = Path.Combine(toolPath, linkedPart);
        string target = Path.Combine(_root, "elsewhere", "x");
        _ = Directory.CreateDirectory(Path.Combine(target, rest));
        _ = Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        _ = Directory.CreateSymbolicLink(link, target);
        string tool = Path.Combine(link, rest);
        Assert.Equal(GateToolDirectoriesTests.GlobalTool(toolPath, "sy11a.lint"), tool, StringComparer.Ordinal);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => StoreOf(tool, known: [OwnStore, null, Home + "/.nuget/packages"]));

        Assert.Equal(UnknownRefusal(Path.Combine(_root, "elsewhere", store), $"{OwnStore}, {Home}/.nuget/packages"), refusal.Message, StringComparer.Ordinal);
        Assert.Empty(GateToolDirectoriesToolPathFolderTests.ToolPathOf(tool, launcher: "/usr/share/dotnet/dotnet"));
    }

    // 531e050d4: a store that is one of the known roots (the caller's NUGET_PACKAGES or ~/.nuget/packages, by any spelling of
    // the same real path) is answered like any other; the home's own ~/.nuget/packages is held by the read-only $HOME (none,
    // not refused). `known` as KnownRoots reads it.
    [Theory]
    [InlineData("/r/env", "/r/env|/r/home/.nuget/packages", true)]
    [InlineData("/r/env", "<null>|/r/env/", true)]
    [InlineData("/r/other-home/.nuget/packages", "<null>|/r/other-home/.nuget/packages", true)]
    [InlineData("/r/home/.nuget/packages", "<null>|/r/home/.nuget/packages", false)]
    public void AKnownRootStore_IsAnsweredWhereNothingHoldsIt(string store, string known, bool answered)
    {
        string[] expected = answered ? [store] : [];

        Assert.Equal(expected, StoreOf(LocalTool(store), known: KnownRoots(known)), StringComparer.Ordinal);
    }

    // 531e050d4: a store that is neither the own store nor a known root is refused before anything else is judged, under /tmp,
    // in a run temp root or under the read-only $HOME too, naming the known roots (the own store first, by real path, each
    // once, empty and relative ones skipped; "none" when none is left).
    [Theory]
    [InlineData("/r/opt/store", OwnStore, "/r/env|/r/home/.nuget/packages", "/r/nuget, /r/env, /r/home/.nuget/packages")]
    [InlineData("/tmp/sy11a-store", OwnStore, "<null>|/r/home/.nuget/packages", "/r/nuget, /r/home/.nuget/packages")]
    [InlineData("/r/run-temp/t", OwnStore, "<null>|/r/home/.nuget/packages", "/r/nuget, /r/home/.nuget/packages")]
    [InlineData("/r/home/apps", OwnStore, "<null>|/r/home/.nuget/packages", "/r/nuget, /r/home/.nuget/packages")]
    [InlineData("/r/opt/store", "/r/nuget/", "/r/nuget|/r/env/", "/r/nuget, /r/env")]
    [InlineData("/r/opt/store", null, "", "none")]
    [InlineData("/r/opt/store", "", "|relative/packages|<null>", "none")]
    public void AStoreNoRunKnows_IsRefused_NamingTheKnownRoots(string store, string? ownStore, string known, string named)
    {
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => StoreOf(LocalTool(store), ownStore, known: KnownRoots(known)));

        Assert.Equal(UnknownRefusal(store, named), refusal.Message, StringComparer.Ordinal);
    }

    // 531e050d4: a known root reached through a link (`<root>/linked` to `<root>/real`) knows the real store, and an unknown
    // store's refusal names a linked known root by its real path.
    [Fact]
    public void AKnownRootThroughALink_KnowsTheRealStore()
    {
        GateToolDirectoriesToolPathFolderTests.SkipUnlessTheRootIsOpen(_root);
        (string real, string linked) = ALinkedStore();

        Assert.Equal([real], StoreOf(LocalTool(real), ownStore: null, known: [linked]), StringComparer.Ordinal);
        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => StoreOf(LocalTool("/r/opt/store"), ownStore: null, known: [linked]));
        Assert.Equal(UnknownRefusal("/r/opt/store", real), refusal.Message, StringComparer.Ordinal);
    }

    // `<root>/real` holding the lint's local layout, and `<root>/linked`, a link to it.
    private (string Real, string Linked) ALinkedStore()
    {
        string real = Path.Combine(_root, "real");
        _ = Directory.CreateDirectory(LocalTool(real));
        string linked = Path.Combine(_root, "linked");
        _ = Directory.CreateSymbolicLink(linked, real);
        return (real, linked);
    }
}
