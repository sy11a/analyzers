using System.Reflection;
using Sy11a.Deps.Inputs;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The check of one evaluated file (issue #971, the #971 SYT-COMPLEX fix): the file's own check first — a shared name's
/// verdict is the cached one, the project's own files are checked anew — then the mention and the offender it carries, then
/// the chain import and the literal import it carries, each followed to the file it names and checked the same way.
/// <para>
/// The check is private to <c>HeadProjects</c> and reads its files from git, so the rows reach it through the walk that
/// calls it — <c>HeadProjects.ReadEvaluatedFilesAsync</c> — by reflection, and put the text of a shared file in the read's
/// own cache, the place git's blob read fills, so no process is started: the tree is built from entries in memory and the
/// one read that would need git is refused before it (a gitlink where a file is expected).
/// </para>
/// <para>
/// Two branches are out of reach here. The arm that checks a file the project's own <c>obj/</c> and user files are read
/// through needs the text of a file no other project reads, and that text comes from git alone — the read never consults its
/// cache for such a path — so the row below pins the predicate that picks the arm, <c>HeadBlobs.Shared</c>, for exactly
/// those files. The null side of the two import lists is dead in production: the verdict of a checked file always names
/// both lists, so the <c>?? []</c> never takes it.
/// </para>
/// </summary>
public sealed class EvaluatedFileCheckTests
{
    private const string Oid = "0123456789abcdef0123456789abcdef01234567";

    private const string Project = "src/a/a.csproj";

    private const BindingFlags NonPublicStatic = BindingFlags.NonPublic | BindingFlags.Static;

    private static readonly MethodInfo _walk = typeof(HeadProjects).GetMethod("ReadEvaluatedFilesAsync", NonPublicStatic)!;

    private static readonly Type _problemLog = typeof(HeadProjects).GetNestedType("ProblemLog", BindingFlags.NonPublic)!;

    private static readonly MethodInfo _problemsOf = _problemLog.GetMethod("ToList", BindingFlags.Public | BindingFlags.Instance)!;

    private static readonly FieldInfo _textsOf = typeof(HeadProjects.HeadBlobs).GetField("_cache", BindingFlags.NonPublic | BindingFlags.Instance)!;

    /// <summary>
    /// A file that declares the property where MSBuild evaluates it: the mention is the refusal. The element sits on line 3.
    /// </summary>
    private static readonly string _declaration = TestText.Lines(
        "<Project>",
        "<PropertyGroup>",
        "<TargetFramework>net8.0</TargetFramework>",
        "</PropertyGroup>",
        "</Project>");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static GitTreeEntry Blob(string path) => new("100644", GitTreeEntryType.Blob, Oid, 10, path);

    private static GitTreeEntry Gitlink(string path) => new("160000", GitTreeEntryType.Commit, Oid, Size: null, path);

    private static HeadTree Tree(params GitTreeEntry[] entries) => new(entries);

    /// <summary>
    /// The blobs of one head, with the texts of the shared files the walk reads: the text of a shared file is what git would
    /// have answered, put in the read's own cache, so the walk never starts a process.
    /// </summary>
    private static HeadProjects.HeadBlobs Blobs(HeadTree tree, params (string Path, string Text)[] texts)
    {
        // The root exists as a belt for the day a row reads a real blob; the lazy batched reader (#934)
        // judges the entry before its git starts (a gitlink is refused without any git start); no request
        // is ever written for such an entry.
        string root = Path.Combine(Path.GetTempPath(), "sy11a-deps-small-tests");
        _ = Directory.CreateDirectory(root);
        HeadProjects.HeadBlobs blobs = new(root, tree);
        Dictionary<string, HeadProjects.BlobText> cache =
            (Dictionary<string, HeadProjects.BlobText>)_textsOf.GetValue(blobs)!;
        foreach ((string path, string text) in texts)
        {
            cache[path] = HeadProjects.BlobText.Read(text);
        }

        return blobs;
    }

    /// <summary>
    /// The walk of one project's evaluated files: whether it refused, and the problems it recorded.
    /// </summary>
    private static async Task<(bool Refused, IReadOnlyList<string> Problems)> WalkAsync(
        HeadTree tree,
        HeadProjects.HeadBlobs blobs)
    {
        object log = Activator.CreateInstance(_problemLog, nonPublic: true)!;
        object?[] arguments = [tree, blobs, Project, log, Token];
        Task<bool> walk = (Task<bool>)_walk.Invoke(null, arguments)!;
        bool refused = await walk;
        IReadOnlyList<string> problems = (IReadOnlyList<string>)_problemsOf.Invoke(log, parameters: null)!;
        return (refused, problems);
    }

    // ---- the file's own check

    [Fact]
    public async Task A_shared_file_that_declares_the_property_is_refusedAsync()
    {
        HeadTree tree = Tree(Blob(Project), Blob("Directory.Build.targets"));
        using HeadProjects.HeadBlobs blobs = Blobs(tree, ("Directory.Build.targets", _declaration));

        (bool refused, IReadOnlyList<string> problems) = await WalkAsync(tree, blobs);

        Assert.True(refused);
        Assert.Equal(
            ["src/a/a.csproj: 'Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks"],
            problems);
    }

    [Fact]
    public async Task A_shared_file_that_defines_a_watched_name_is_refusedAsync()
    {
        HeadTree tree = Tree(Blob(Project), Blob("Directory.Build.targets"));
        using HeadProjects.HeadBlobs blobs = Blobs(tree, ("Directory.Build.targets", TestText.Lines(
            "<Project>",
            "<PropertyGroup>",
            "<CustomAfterMicrosoftCommonTargets>x</CustomAfterMicrosoftCommonTargets>",
            "</PropertyGroup>",
            "</Project>")));

        (bool refused, IReadOnlyList<string> problems) = await WalkAsync(tree, blobs);

        Assert.True(refused);
        Assert.Equal(
            ["src/a/a.csproj: the property 'CustomAfterMicrosoftCommonTargets' at Directory.Build.targets:3 may set the target frameworks or change the files MSBuild imports"],
            problems);
    }

    [Fact]
    public async Task A_file_the_tree_carries_as_a_gitlink_is_refused_by_the_readAsync()
    {
        HeadTree tree = Tree(Blob(Project), Gitlink("Directory.Build.targets"));
        using HeadProjects.HeadBlobs blobs = Blobs(tree);

        (bool refused, IReadOnlyList<string> problems) = await WalkAsync(tree, blobs);

        Assert.True(refused);
        Assert.Equal(
            ["src/a/a.csproj: Directory.Build.targets: a symbolic link is not read as file content"],
            problems);
    }

    // ---- the visited set: one file is checked once

    [Fact]
    public async Task A_file_two_imports_reach_is_checked_onceAsync()
    {
        HeadTree tree = Tree(Blob(Project), Blob("Directory.Build.targets"));
        using HeadProjects.HeadBlobs blobs = Blobs(tree, ("Directory.Build.targets", TestText.Lines(
            "<Project>",
            "<PropertyGroup>",
            "<TargetFramework>net8.0</TargetFramework>",
            "</PropertyGroup>",
            "<Import Project=\"Directory.Build.targets\" />",
            "</Project>")));

        (bool refused, IReadOnlyList<string> problems) = await WalkAsync(tree, blobs);

        Assert.True(refused);
        Assert.Equal(
            ["src/a/a.csproj: 'Directory.Build.targets' mentions TargetFramework, so it may set the target frameworks"],
            problems);
    }

    // ---- the chain import the walk follows

    [Fact]
    public async Task The_chain_import_is_followed_to_the_file_aboveAsync()
    {
        HeadTree tree = Tree(Blob(Project), Blob("src/Directory.Build.targets"), Blob("Directory.Build.props"));
        using HeadProjects.HeadBlobs blobs = Blobs(
            tree,
            ("src/Directory.Build.targets", TestText.Lines(
                "<Project>",
                "<Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" />",
                "</Project>")),
            ("Directory.Build.props", _declaration));

        (bool refused, IReadOnlyList<string> problems) = await WalkAsync(tree, blobs);

        Assert.True(refused);
        Assert.Equal(
            ["src/a/a.csproj: 'Directory.Build.props' mentions TargetFramework, so it may set the target frameworks"],
            problems);
    }

    [Fact]
    public async Task A_chain_import_no_directory_above_carries_is_refusedAsync()
    {
        HeadTree tree = Tree(Blob(Project), Blob("src/Directory.Build.targets"));
        using HeadProjects.HeadBlobs blobs = Blobs(tree, ("src/Directory.Build.targets", TestText.Lines(
            "<Project>",
            "<Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" />",
            "</Project>")));

        (bool refused, IReadOnlyList<string> problems) = await WalkAsync(tree, blobs);

        Assert.True(refused);
        Assert.Equal(
            ["src/a/a.csproj: the Import at src/Directory.Build.targets:2 chains to Directory.Build.props, which no directory above carries"],
            problems);
    }

    // ---- the literal import the walk follows

    [Fact]
    public async Task The_literal_import_is_followed_to_the_file_it_namesAsync()
    {
        HeadTree tree = Tree(Blob(Project), Blob("Directory.Build.targets"), Blob("Directory.Build.props"));
        using HeadProjects.HeadBlobs blobs = Blobs(
            tree,
            ("Directory.Build.targets", TestText.Lines(
                "<Project>",
                "<Import Project=\"Directory.Build.props\" />",
                "</Project>")),
            ("Directory.Build.props", _declaration));

        (bool refused, IReadOnlyList<string> problems) = await WalkAsync(tree, blobs);

        Assert.True(refused);
        Assert.Equal(
            ["src/a/a.csproj: 'Directory.Build.props' mentions TargetFramework, so it may set the target frameworks"],
            problems);
    }

    [Fact]
    public async Task A_literal_import_that_names_no_tracked_file_is_refusedAsync()
    {
        HeadTree tree = Tree(Blob(Project), Blob("Directory.Build.targets"));
        using HeadProjects.HeadBlobs blobs = Blobs(tree, ("Directory.Build.targets", TestText.Lines(
            "<Project>",
            "<Import Project=\"missing.targets\" />",
            "</Project>")));

        (bool refused, IReadOnlyList<string> problems) = await WalkAsync(tree, blobs);

        Assert.True(refused);
        Assert.Equal(
            ["src/a/a.csproj: the Import at Directory.Build.targets:2 names missing.targets, which is not a blob in the repository"],
            problems);
    }

    // ---- the shared verdict and the project's own files

    [Fact]
    public async Task The_verdict_of_a_shared_file_is_computed_onceAsync()
    {
        HeadTree tree = Tree(Blob(Project), Blob("Directory.Build.rsp"));
        using HeadProjects.HeadBlobs blobs = Blobs(tree, ("Directory.Build.rsp", "-nologo"));
        int calls = 0;
        HeadProjects.SharedVerdict Check(string path, string text)
        {
            calls++;
            return new HeadProjects.SharedVerdict(MentionsTargetFramework: false, path + "|" + text, [], []);
        }

        HeadProjects.SharedVerdict first = await blobs.VerdictAsync("Directory.Build.rsp", (path, text) => Check(path, text), Token);
        HeadProjects.SharedVerdict second = await blobs.VerdictAsync("Directory.Build.rsp", (path, text) => Check(path, text), Token);

        Assert.Equal(1, calls);
        Assert.Equal(first, second);
        Assert.Equal("Directory.Build.rsp|-nologo", first.Offender);
    }

    [Fact]
    public void The_projects_own_obj_and_user_files_are_not_the_shared_names()
    {
        Assert.False(HeadProjects.HeadBlobs.Shared("src/a/obj/a.csproj.g.props"));
        Assert.False(HeadProjects.HeadBlobs.Shared("src/a/obj/a.csproj.nuget.g.targets"));
        Assert.False(HeadProjects.HeadBlobs.Shared("src/a/a.csproj.user"));
        Assert.True(HeadProjects.HeadBlobs.Shared("src/a/Directory.Build.targets"));
    }
}
