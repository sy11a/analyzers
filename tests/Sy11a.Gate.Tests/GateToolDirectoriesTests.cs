using System.Runtime.Versioning;
using System.Xml.Linq;

namespace Sy11a.Gate.Tests;

/// <summary>
/// #1369 S3-2: the gate's installed tool folders beside the running tool (<see cref="GateToolDirectories"/>). A tool run from a
/// local-tool store (<c>&lt;root&gt;/&lt;id&gt;/&lt;ver&gt;/tools/&lt;tfm&gt;/any</c>) or from a global or <c>--tool-path</c>
/// store (<c>&lt;path&gt;/.store/&lt;id&gt;/&lt;ver&gt;/&lt;id&gt;/&lt;ver&gt;/tools/&lt;tfm&gt;/any</c>) answers every existing
/// <c>&lt;store&gt;/sy11a.{lint,arch,test,docs}</c>; a <c>bin/</c> dev build answers none. A folder reached through a link and a
/// folder that is or contains a writable root are refused with the exact text. The id list is pinned against the PackageId of
/// the six tool projects. Real file system, Linux only (decision 0009).
/// The Opus review's MAJOR on #1369 S3-2: <see cref="GateToolDirectories.ReadOnlyFoldersIn"/> answers and refuses the same for
/// an explicit store (the lint's packages root, whatever layout the running tool has). The rows that take an <c>entry</c> run
/// each case through both doors, the tool directory (<c>tool</c>) and the explicit store (<c>store</c>). Vacuity: the
/// <c>store</c> rows, <see cref="ReadOnlyFoldersIn_AnswersExactlyTheExistingIdFolders"/> and
/// <see cref="ReadOnlyFoldersIn_OfAMissingOrEmptyStore_IsEmpty"/> fail on HEAD~1, where the method does not exist (compile
/// level); the <c>tool</c> rows pin the behaviour HEAD~1 already had and pass there.
/// #1506: <see cref="GateToolDirectories.AbsentFoldersIn"/> answers the ids a store lacks (no entry, no dangling link), by the
/// store's real path, and refuses one that is or contains a writable root; <see cref="GateToolDirectories.CreatePlaceholders"/>
/// makes each an empty folder, refusing one it cannot create and one reached through a link. Vacuity: every
/// <c>AbsentFoldersIn_</c> and <c>CreatePlaceholders_</c> row fails on HEAD~1, where neither method exists (compile level).
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class GateToolDirectoriesTests : IDisposable
{
    private const string Subject = "the restore sandbox";

    // The two doors of the rows that take an entry: the running tool's directory, or the explicit store.
    private const string ByTool = "tool";

    private const string ByStore = "store";

    private static readonly string[] _toolProjects = ["Sy11a.Lint", "Sy11a.Arch", "Sy11a.Test", "Sy11a.Docs", "Sy11a.Git", "Sy11a.Opsec"];

    // The gate's ids in the gate's order (TheIdList pins the production list against the projects).
    private static readonly string[] _gateIds = ["sy11a.lint", "sy11a.arch", "sy11a.test", "sy11a.docs", "sy11a.git", "sy11a.opsec"];

    private readonly TempDirectory _temp = new();

    // The temp root by its real path: the refusals name real paths.
    private readonly string _root;

    public GateToolDirectoriesTests() => _root = PathHelper.ResolveFinal(_temp.Path) ?? _temp.Path;

    public void Dispose() => _temp.Dispose();

    private static void SkipUnlessLinux() => Assert.SkipUnless(OperatingSystem.IsLinux(), "the tool sandboxes are Linux only (decision 0009)");

    private string Under(params string[] parts) => Path.Combine([_root, .. parts]);

    private string Made(params string[] parts) => Directory.CreateDirectory(Under(parts)).FullName;

    // Each `<id>/<version>` of `idVersions` made in `store`.
    private static void MadeIn(string store, params string[] idVersions)
    {
        foreach (string idVersion in idVersions)
        {
            _ = Directory.CreateDirectory(Path.Combine(store, idVersion));
        }
    }

    // The tool directory of `id` in the local-tool store `store`.
    private static string LocalTool(string store, string id) => Path.Combine(store, id, "1.2.3", "tools", "net10.0", "any");

    // The checked folders of `store` through `entry`: an installed sy11a-arch in it (the tool directory ByTool passes), then
    // ReadOnlyFolders of that tool directory or ReadOnlyFoldersIn of the store itself.
    private static IReadOnlyList<string> Folders(string entry, string store, IReadOnlyList<string> writableRoots)
    {
        string tool = Directory.CreateDirectory(LocalTool(store, "sy11a.arch")).FullName;
        return entry is ByStore
            ? GateToolDirectories.ReadOnlyFoldersIn(store, writableRoots, Subject)
            : GateToolDirectories.ReadOnlyFolders(tool, writableRoots, Subject);
    }

    // The refusal of a gate folder reached through a link, naming what the link reaches.
    internal static string LinkRefusal(string folder, string reached) =>
        $"the gate's tool folder {folder} is reached through a link ({reached}); the restore sandbox binds it read-only by its spelling, which the link could carry elsewhere, so it cannot keep the gate's tools read-only (decision 0009, #1369 S3)";

    // The refusal of a gate folder that is or contains the writable root `writable`.
    internal static string CoveringRefusal(string folder, string writable) =>
        $"the gate's tool folder {folder} is or contains the writable root {writable}; the restore sandbox cannot keep the gate's tools read-only without closing that root (decision 0009, #1369 S3)";

    // The refusal of a placeholder whose store is reached through a link (#1506): CreatePlaceholders refuses it before
    // anything is created.
    private static string StoreLinkRefusal(string store, string folder, string reached) =>
        $"the store {store} of the gate's tool folder placeholder {folder} is reached through a link ({reached}); the restore sandbox would create the placeholder at the link's target and bind its spelling, so it cannot keep the gate's tools read-only (decision 0009, #1506)";

    // `actual` is exactly `<store>/<id>` for each of `ids`, in that order.
    private static void AssertIdFolders(string store, IReadOnlyList<string> actual, params string[] ids)
        => Assert.Equal([.. ids.Select(id => Path.Combine(store, id))], actual);

    // The tool directory of `id` in the global or --tool-path store under `path`.
    internal static string GlobalTool(string path, string id) => Path.Combine(path, ".store", id, "1.2.3", id, "1.2.3", "tools", "net10.0", "any");

    // The store of each layout; the tail alone decides, the trailing separator does not count.
    [Theory]
    [InlineData("/r/nuget/sy11a.arch/1.2.3/tools/net10.0/any", "/r/nuget")]
    [InlineData("/r/nuget/sy11a.lint/0.1.0/tools/net11.0/any/", "/r/nuget")]
    [InlineData("/r/p/.store/sy11a.arch/1.2.3/sy11a.arch/1.2.3/tools/net10.0/any", "/r/p/.store")]
    [InlineData("/r/p/.store/sy11a.docs/9.9.9/sy11a.docs/9.9.9/tools/net10.0/any/", "/r/p/.store")]
    public void Store_OfARecognisedLayout_IsItsStore(string toolDirectory, string expected)
        => Assert.Equal(expected, GateToolDirectories.Store(toolDirectory), StringComparer.Ordinal);

    // A dev build from bin/, a package id that is not the gate's, a tail that is not tools/<tfm>/any, and a path too short for
    // the local layout: no store.
    [Theory]
    [InlineData("/r/repo/src/Sy11a.Arch/bin/Debug/net10.0")]
    [InlineData("/r/repo/src/Sy11a.Arch/bin/Debug/net10.0/")]
    [InlineData("/r/nuget/other.tool/1.2.3/tools/net10.0/any")]
    [InlineData("/r/nuget/sy11a.arch/1.2.3/tools/net10.0/win")]
    [InlineData("/r/nuget/sy11a.arch/1.2.3/lib/net10.0/any")]
    [InlineData("/sy11a.arch/1.2.3/tools/net10.0/any")]
    public void Store_OfAnyOtherPath_IsNull(string toolDirectory)
        => Assert.Null(GateToolDirectories.Store(toolDirectory));

    // A dev build run from bin/ binds no gate tool folder, even with tool folders beside the repository.
    [Fact]
    public void ADevBuildFromBin_HasNoToolFolders()
    {
        SkipUnlessLinux();
        string bin = Made("repo", "src", "Sy11a.Arch", "bin", "Debug", "net10.0");
        _ = Made("repo", "src", "sy11a.lint");

        Assert.Empty(GateToolDirectories.ReadOnlyFolders(bin, [], Subject));
    }

    // A local store: the id folders that exist, in the gate's id order (lint, arch, test, docs); a missing id adds nothing.
    [Fact]
    public void ALocalStore_AnswersOnlyTheExistingIdFolders()
    {
        SkipUnlessLinux();
        string store = Made("nuget");
        string tool = Directory.CreateDirectory(LocalTool(store, "sy11a.arch")).FullName;
        MadeIn(store, "sy11a.docs/0.9.0", "other.tool/1.0.0");

        IReadOnlyList<string> folders = GateToolDirectories.ReadOnlyFolders(tool, [], Subject);

        Assert.Equal([Path.Combine(store, "sy11a.arch"), Path.Combine(store, "sy11a.docs")], folders);
    }

    // A global or --tool-path store: the id folders of <path>/.store, never <path>/.store/<id>/<ver>.
    [Fact]
    public void AGlobalStore_AnswersTheIdFoldersOfTheDotStore()
    {
        SkipUnlessLinux();
        string path = Made("tools");
        string tool = Directory.CreateDirectory(GlobalTool(path, "sy11a.arch")).FullName;
        _ = Directory.CreateDirectory(GlobalTool(path, "sy11a.lint"));
        string store = Path.Combine(path, ".store");

        IReadOnlyList<string> folders = GateToolDirectories.ReadOnlyFolders(tool, [], Subject);

        Assert.Equal([Path.Combine(store, "sy11a.lint"), Path.Combine(store, "sy11a.arch")], folders);
    }

    // An explicit store: exactly the gate's id folders it holds, in the gate's id order; the ids it lacks and a stranger add
    // nothing.
    [Fact]
    public void ReadOnlyFoldersIn_AnswersExactlyTheExistingIdFolders()
    {
        SkipUnlessLinux();
        string store = Made("nuget");
        MadeIn(store, "sy11a.opsec/0.2.0", "sy11a.docs/0.9.0", "sy11a.lint/1.0.0", "other.tool/1.0.0");

        AssertIdFolders(store, GateToolDirectories.ReadOnlyFoldersIn(store, [], Subject), "sy11a.lint", "sy11a.docs", "sy11a.opsec");
    }

    // A store that is not there, or holds none of the gate's ids: no folder, no refusal.
    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    public void ReadOnlyFoldersIn_OfAMissingOrEmptyStore_IsEmpty(string shape)
    {
        SkipUnlessLinux();
        string store = shape is "empty" ? Made("nuget") : Under("nuget");

        Assert.Empty(GateToolDirectories.ReadOnlyFoldersIn(store, [], Subject));
    }

    // A tool directory or a store spelled through a link is resolved first: the folders are those of the real store.
    [Theory]
    [InlineData(ByTool)]
    [InlineData(ByStore)]
    public void AStoreSpelledThroughALink_AnswersTheRealStoresFolders(string entry)
    {
        SkipUnlessLinux();
        string store = Made("nuget");
        _ = Directory.CreateDirectory(LocalTool(store, "sy11a.test"));
        TestLinks.Dir(Under("nuget-link"), store);

        IReadOnlyList<string> folders = Folders(entry, Under("nuget-link"), []);

        Assert.Equal([Path.Combine(store, "sy11a.arch"), Path.Combine(store, "sy11a.test")], folders);
    }

    // A sibling id folder that is a link, live or dangling: its read-only bind would follow the link and leave the spelling
    // writable.
    [Theory]
    [InlineData(ByTool, "live")]
    [InlineData(ByTool, "dangling")]
    [InlineData(ByStore, "live")]
    [InlineData(ByStore, "dangling")]
    public void ASiblingReachedThroughALink_IsRefusedWithTheExactText(string entry, string shape)
    {
        SkipUnlessLinux();
        string store = Made("nuget");
        string elsewhere = shape is "live" ? Made("elsewhere") : Under("gone");
        string sibling = Path.Combine(store, "sy11a.lint");
        TestLinks.Dir(sibling, elsewhere);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Folders(entry, store, []));

        Assert.Equal(LinkRefusal(sibling, elsewhere), refusal.Message, StringComparer.Ordinal);
    }

    // A sibling that is a writable root, or holds one: the read-only bind, mounted after the writable ones, would close it.
    // Blank writable entries are skipped.
    [Theory]
    [InlineData(ByTool, "is")]
    [InlineData(ByTool, "contains")]
    [InlineData(ByStore, "is")]
    [InlineData(ByStore, "contains")]
    public void ASiblingThatIsOrContainsAWritableRoot_IsRefusedWithTheExactText(string entry, string shape)
    {
        SkipUnlessLinux();
        string store = Made("nuget");
        string sibling = Made("nuget", "sy11a.test");
        string writable = shape is "is" ? sibling : Made("nuget", "sy11a.test", "run");

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => Folders(entry, store, [string.Empty, " ", writable]));

        Assert.Equal(CoveringRefusal(sibling, writable), refusal.Message, StringComparer.Ordinal);
    }

    // A writable root equal to the store (the packages root of the lint's restore) or beside the folders, a name that merely
    // shares a folder's prefix included, is no refusal; blank entries are skipped.
    [Theory]
    [InlineData(ByTool)]
    [InlineData(ByStore)]
    public void AWritableRootBesideOrAboveTheFolders_IsNotRefused(string entry)
    {
        SkipUnlessLinux();
        string store = Made("nuget");

        IReadOnlyList<string> folders = Folders(entry, store, [string.Empty, " ", "\t", store, Made("nuget", "sy11a.arch-other"), Made("repo")]);

        Assert.Equal([Path.Combine(store, "sy11a.arch")], folders);
    }

    // #1506: the ids a store lacks, in the gate's id order. A stranger and an id folder that is there add nothing, nor do a
    // regular file and a dangling link at an id: both are entries (InStore), so ReadOnlyFoldersIn binds the file as it is and
    // refuses the link by name, and neither becomes a placeholder.
    [Fact]
    public void AbsentFoldersIn_AnswersTheIdsTheStoreLacks_InTheGatesIdOrder()
    {
        SkipUnlessLinux();
        string store = Made("nuget");
        MadeIn(store, "sy11a.lint/1.0.0", "other.tool/1.0.0");
        File.WriteAllText(Path.Combine(store, "sy11a.git"), "a file");
        TestLinks.Dir(Path.Combine(store, "sy11a.docs"), Under("gone"));

        AssertIdFolders(store, GateToolDirectories.AbsentFoldersIn(store, [], Subject), "sy11a.arch", "sy11a.test", "sy11a.opsec");
    }

    // A store that is not there lacks every id (its spelling stands for its real path); a store spelled through a link
    // answers every id under the real store, the spelling ReadOnlyFoldersIn binds.
    [Theory]
    [InlineData("missing")]
    [InlineData("linked")]
    public void AbsentFoldersIn_OfAMissingOrLinkedStore_AnswersEveryIdUnderTheRealStore(string shape)
    {
        SkipUnlessLinux();
        string store = Under("nuget");
        string spelled = store;
        if (shape is "linked")
        {
            _ = Directory.CreateDirectory(store);
            spelled = Under("nuget-link");
            TestLinks.Dir(spelled, store);
        }

        IReadOnlyList<string> absent = GateToolDirectories.AbsentFoldersIn(spelled, [], Subject);

        Assert.Equal([.. _gateIds.Select(id => Path.Combine(store, id))], absent);
    }

    // An absent id that is a writable root of the plan, or holds one: its read-only placeholder would close that root. The
    // refusal comes before anything is created; blank writable entries are skipped.
    [Theory]
    [InlineData("is")]
    [InlineData("contains")]
    public void AbsentFoldersIn_AnAbsentIdThatIsOrContainsAWritableRoot_IsRefusedWithTheExactText(string shape)
    {
        SkipUnlessLinux();
        string store = Made("nuget");
        string placeholder = Path.Combine(store, "sy11a.docs");
        string writable = shape is "is" ? placeholder : Path.Combine(placeholder, "run");

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => GateToolDirectories.AbsentFoldersIn(store, [string.Empty, " ", writable], Subject));

        Assert.Equal(CoveringRefusal(placeholder, writable), refusal.Message, StringComparer.Ordinal);
        Assert.False(Path.Exists(placeholder));
    }

    // #1506: each placeholder becomes an empty folder, its missing parents included; one an earlier plan left there stays.
    [Fact]
    public void CreatePlaceholders_MakesEachAnEmptyFolder()
    {
        SkipUnlessLinux();
        string[] folders = [Path.Combine(Made("nuget"), "sy11a.arch"), Under("other", "nuget", "sy11a.git")];
        _ = Directory.CreateDirectory(folders[0]);

        GateToolDirectories.CreatePlaceholders(folders, Subject);

        Assert.All(folders, folder => Assert.Empty(Directory.EnumerateFileSystemEntries(folder)));
    }

    // A placeholder that cannot be created (its store is a regular file) is the plan's refusal, never a skipped bind; the
    // file system's reason rides along as the inner exception.
    [Fact]
    public void CreatePlaceholders_AFolderThatCannotBeCreated_IsRefused()
    {
        SkipUnlessLinux();
        string store = Under("nuget");
        File.WriteAllText(store, "a file");
        string placeholder = Path.Combine(store, "sy11a.lint");

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => GateToolDirectories.CreatePlaceholders([placeholder], Subject));

        Assert.StartsWith($"the gate's tool folder placeholder {placeholder} cannot be created: ", refusal.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            "; the restore sandbox binds it read-only so the restore cannot plant a gate tool there (decision 0009, #1506)", refusal.Message, StringComparison.Ordinal);
        _ = Assert.IsType<IOException>(refusal.InnerException, exactMatch: false);
    }

    // A placeholder reached through a link once created (a link planted at it to a live folder) is refused as
    // ReadOnlyFoldersIn refuses one: its read-only bind would follow the link.
    [Fact]
    public void CreatePlaceholders_AFolderReachedThroughALink_IsRefusedWithTheExactText()
    {
        SkipUnlessLinux();
        string store = Made("nuget");
        string elsewhere = Made("elsewhere");
        string placeholder = Path.Combine(store, "sy11a.lint");
        TestLinks.Dir(placeholder, elsewhere);

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => GateToolDirectories.CreatePlaceholders([placeholder], Subject));

        Assert.Equal(LinkRefusal(placeholder, elsewhere), refusal.Message, StringComparer.Ordinal);
    }

    // #1506 (the Opus final review's minor 3): a placeholder whose store is spelled through a link is refused BEFORE anything
    // is created, naming the store and its real path; no folder appears at the link's target. Vacuity: fails on the commit
    // before "#1506 review MAJOR", where the placeholder was created at the target first and refused by LinkRefusal.
    [Fact]
    public void CreatePlaceholders_AStoreReachedThroughALink_IsRefusedBeforeCreatingAnything()
    {
        SkipUnlessLinux();
        string store = Made("nuget");
        string linked = Under("nuget-link");
        TestLinks.Dir(linked, store);
        string placeholder = Path.Combine(linked, "sy11a.lint");

        BuildSandboxException refusal = Assert.Throws<BuildSandboxException>(() => GateToolDirectories.CreatePlaceholders([placeholder], Subject));

        Assert.Equal(StoreLinkRefusal(linked, placeholder, store), refusal.Message, StringComparer.Ordinal);
        Assert.False(Path.Exists(Path.Combine(store, "sy11a.lint")));
    }

    // The id list is the PackageId of the six gate tool projects (each a PackAsTool project), lower case as NuGet spells the
    // folders: a store holding every one of them and a stranger answers exactly those, in the projects' order.
    [Fact]
    public void TheIdList_IsThePackageIdOfTheFourToolProjects()
    {
        SkipUnlessLinux();
        string[] ids = [.. _toolProjects.Select(project => string.Concat(PackageIdOf(project).Select(c => char.ToLowerInvariant(c))))];
        string store = Made("nuget");
        foreach (string id in (string[])[.. ids, "sy11a.other"])
        {
            _ = Directory.CreateDirectory(LocalTool(store, id));
        }

        IReadOnlyList<string> folders = GateToolDirectories.Installed(LocalTool(store, ids[0]));

        Assert.Equal([.. ids.Select(id => Path.Combine(store, id))], folders);
    }

    // The PackageId of src/<project>/<project>.csproj, which must be a PackAsTool project.
    private static string PackageIdOf(string project)
    {
        string path = Path.Combine(Sy11a.Lint.Tests.RepositoryRoot.Find(), "src", project, project + ".csproj");
        XElement properties = XDocument.Load(path).Root!;
        Assert.Equal("true", properties.Descendants("PackAsTool").Single().Value.Trim(), StringComparer.Ordinal);
        return properties.Descendants("PackageId").First(element => element.Parent?.Name == "PropertyGroup").Value.Trim();
    }
}
