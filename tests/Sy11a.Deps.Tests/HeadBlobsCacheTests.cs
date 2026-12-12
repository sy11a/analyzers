using Sy11a.Deps.Inputs;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Deps.Tests;

/// <summary>
/// What the head read keeps in memory (0011 R-062, review 1.4 item 5): only the shared build files - <c>Directory.Build.props</c>,
/// <c>Directory.Build.targets</c>, <c>Directory.Build.rsp</c> and <c>Directory.Packages.props</c>, which many projects reach -
/// are cached by path; project files, solutions and the per-project files are read again from git each time and nothing of them is
/// kept. The cache is observable through the read itself: a cached path answers the one text instance each time, an uncached path a fresh one.
/// </summary>
[Collection(InProcessGroup.Name)]
public sealed class HeadBlobsCacheTests
{
    private const string Xml = "<Project />";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<HeadProjects.HeadBlobs> OpenAsync(TempRepository repository)
    {
        HeadCommitResult read = await HeadCommit.ReadAsync(repository.WorkDirectory, "HEAD", Token);
        HeadCommit head = read.Head ?? throw new InvalidOperationException(read.Problem);
        return new HeadProjects.HeadBlobs(head.Root, head.Tree);
    }

    private static async Task<string?> TextAsync(HeadProjects.HeadBlobs blobs, string path)
        => (await blobs.ReadAsync(path, Token)).Text;

    [Fact]
    public async Task Only_the_four_shared_build_files_are_cached_by_pathAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(
            Token,
            ("Directory.Build.props", Xml),
            ("Directory.Build.targets", Xml),
            ("Directory.Build.rsp", "-nologo"),
            ("Directory.Packages.props", Xml),
            ("src/Directory.Build.props", Xml),
            ("src/a/a.csproj", Xml),
            ("src/a/a.csproj.user", Xml),
            ("src/a/obj/a.csproj.g.props", Xml),
            ("app.sln", "nothing"));
        using HeadProjects.HeadBlobs blobs = await OpenAsync(repository);

        string[] shared = ["Directory.Build.props", "Directory.Build.targets", "Directory.Build.rsp", "Directory.Packages.props", "src/Directory.Build.props"];
        string[] own = ["src/a/a.csproj", "src/a/a.csproj.user", "app.sln", "src/a/obj/a.csproj.g.props"];
        foreach (string path in shared)
        {
            Assert.Same(await TextAsync(blobs, path), await TextAsync(blobs, path));
        }

        foreach (string path in own)
        {
            string? first = await TextAsync(blobs, path);
            Assert.NotNull(first);
            Assert.NotSame(first, await TextAsync(blobs, path));
        }
    }

    [Fact]
    public async Task A_project_file_is_read_again_each_time_and_never_keptAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", "<Project><A /></Project>"));
        using HeadProjects.HeadBlobs blobs = await OpenAsync(repository);

        string? first = await TextAsync(blobs, "a.csproj");
        string? second = await TextAsync(blobs, "a.csproj");

        Assert.Equal("<Project><A /></Project>", first);
        Assert.Equal(first, second);
        Assert.NotSame(first, second);
    }

    [Fact]
    public async Task A_shared_file_read_twice_is_one_entry_with_the_same_textAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("src/Directory.Build.targets", "<Project><T /></Project>"));
        using HeadProjects.HeadBlobs blobs = await OpenAsync(repository);

        string? first = await TextAsync(blobs, "src/Directory.Build.targets");
        string? second = await TextAsync(blobs, "src/Directory.Build.targets");

        Assert.Equal("<Project><T /></Project>", first);
        Assert.Same(first, second);
    }

    [Fact]
    public async Task A_build_file_name_in_another_case_is_not_a_shared_file_and_is_not_cachedAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("directory.build.props", Xml), ("Directory.build.targets", Xml));
        using HeadProjects.HeadBlobs blobs = await OpenAsync(repository);

        Assert.NotSame(await TextAsync(blobs, "directory.build.props"), await TextAsync(blobs, "directory.build.props"));
        Assert.NotSame(await TextAsync(blobs, "Directory.build.targets"), await TextAsync(blobs, "Directory.build.targets"));
    }

    [Fact]
    public async Task A_path_the_tree_lacks_is_a_refusal_naming_the_pathAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Xml));
        using HeadProjects.HeadBlobs blobs = await OpenAsync(repository);

        HeadProjects.BlobText read = await blobs.ReadAsync("missing.csproj", Token);

        Assert.Null(read.Text);
        Assert.Equal("missing.csproj: no such path in the head tree", read.Problem);
    }

    [Fact]
    public async Task A_path_the_tree_lacks_is_quoted_in_the_refusal_cut_at_the_capAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Xml));
        using HeadProjects.HeadBlobs blobs = await OpenAsync(repository);
        string missing = new string('m', 100) + ".csproj";

        HeadProjects.BlobText read = await blobs.ReadAsync(missing, Token);

        Assert.Equal(RepositoryText.Quoted(missing) + ": no such path in the head tree", read.Problem);
        Assert.Equal(new string('m', 79) + "…: no such path in the head tree", read.Problem);
    }

    // ---- the entry is judged before the batch starts git

    [Fact]
    public async Task A_gitlink_entry_is_refused_by_the_entry_judgment_before_any_git_startsAsync()
    {
        // The root does not exist: a git start in it would fail with a start failure, so the entry judgment's own words
        // prove the judgment ran first and no batch was started.
        string missingRoot = Path.Combine(Path.GetTempPath(), "sy11a-no-such-root-" + Guid.NewGuid().ToString("N"));
        HeadTree tree = new(new GitTreeEntry[] { new("160000", GitTreeEntryType.Commit, "0123456789abcdef0123456789abcdef01234567", Size: null, "sub") });
        using HeadProjects.HeadBlobs blobs = new(missingRoot, tree);

        HeadProjects.BlobText read = await blobs.ReadAsync("sub", Token);
        HeadProjects.BlobText again = await blobs.ReadAsync("sub", Token);

        Assert.Null(read.Text);
        Assert.Equal("sub: a symbolic link is not read as file content", read.Problem);
        Assert.Equal(read.Problem, again.Problem);
    }

    // ---- the verdict of a shared file is computed once (d09s)

    [Theory]
    [InlineData("Directory.Build.props", true)]
    [InlineData("src/a/Directory.Build.targets", true)]
    [InlineData("Directory.Build.rsp", true)]
    [InlineData("deep/er/Directory.Packages.props", true)]
    [InlineData("src/a/a.csproj", false)]
    [InlineData("src/a/a.csproj.user", false)]
    [InlineData("src/a/obj/a.csproj.g.props", false)]
    [InlineData("app.sln", false)]
    [InlineData("directory.build.props", false)]
    public void Only_the_four_build_file_names_are_shared(string path, bool shared)
        => Assert.Equal(shared, HeadProjects.HeadBlobs.Shared(path));

    [Fact]
    public async Task The_verdict_of_a_shared_file_is_computed_once_and_answered_from_the_cacheAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.rsp", "-nologo"));
        using HeadProjects.HeadBlobs blobs = await OpenAsync(repository);
        int calls = 0;
        HeadProjects.SharedVerdict Check(string path, string text)
        {
            calls++;
            return new HeadProjects.SharedVerdict(MentionsTargetFramework: true, path + "|" + text, [], []);
        }

        HeadProjects.SharedVerdict first = await blobs.VerdictAsync("Directory.Build.rsp", (path, text) => Check(path, text), Token);
        HeadProjects.SharedVerdict second = await blobs.VerdictAsync("Directory.Build.rsp", (path, text) => Check(path, text), Token);

        Assert.Equal(1, calls);
        Assert.Equal(new HeadProjects.SharedVerdict(MentionsTargetFramework: true, "Directory.Build.rsp|-nologo", [], []), first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Each_shared_file_has_its_own_verdictAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("Directory.Build.rsp", "one"), ("src/Directory.Build.rsp", "two"));
        using HeadProjects.HeadBlobs blobs = await OpenAsync(repository);
        int calls = 0;
        HeadProjects.SharedVerdict Check(string text)
        {
            calls++;
            return new HeadProjects.SharedVerdict(MentionsTargetFramework: false, text, [], []);
        }

        HeadProjects.SharedVerdict root = await blobs.VerdictAsync("Directory.Build.rsp", (_, text) => Check(text), Token);
        HeadProjects.SharedVerdict nested = await blobs.VerdictAsync("src/Directory.Build.rsp", (_, text) => Check(text), Token);

        Assert.Equal(2, calls);
        Assert.Equal("one", root.Offender);
        Assert.Equal("two", nested.Offender);
    }

    [Fact]
    public async Task A_shared_file_the_tree_lacks_has_no_verdict_and_the_check_never_runsAsync()
    {
        using TempRepository repository = await RepositoryFiles.CreateAsync(Token, ("a.csproj", Xml));
        using HeadProjects.HeadBlobs blobs = await OpenAsync(repository);
        int calls = 0;
        HeadProjects.SharedVerdict Check()
        {
            calls++;
            return new HeadProjects.SharedVerdict(MentionsTargetFramework: true, "never", [], []);
        }

        HeadProjects.SharedVerdict first = await blobs.VerdictAsync("Directory.Build.targets", (_, _) => Check(), Token);
        HeadProjects.SharedVerdict second = await blobs.VerdictAsync("Directory.Build.targets", (_, _) => Check(), Token);

        Assert.Equal(0, calls);
        Assert.Equal(default, first);
        Assert.Equal(default, second);
    }
}
