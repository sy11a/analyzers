using Sy11a.Deps.Cli;
using Sy11a.Gate.GitProcess;
using Sy11a.Gate.Settings;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The one head-tree settings reader both gates share (issue #975): the settings file of a commit and the paths that commit
/// tracks, read through the gate's object reads. A commit that holds no settings file is the defaults; a settings file that
/// cannot be read is the reader's own problem; the blob of the file is capped at 1 MiB. These are unit tests: the listing the
/// caller holds carries the entries, and every refusal happens before git runs.
/// </summary>
public sealed class HeadTreeSettingsRepositoryTests
{
    // The object id of an entry that is never read: a tree that holds no settings file is never read at all.
    private const string Oid = "0123456789abcdef0123456789abcdef01234567";

    private const string SettingsFile = "sy11a-analyzers.json";

    // The cap of the settings file blob: 1 MiB, far past any honest settings file.
    private const long SettingsFileCapBytes = 1_048_576;

    // The root of a repository no read of git objects reaches: every read here is answered before git runs.
    private static string Root => Path.Combine(Path.GetTempPath(), "sy11a-deps-no-repository");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static GitTreeEntry Blob(string path, long? size = 10)
        => new("100644", GitTreeEntryType.Blob, Oid, size, path);

    [Fact]
    public async Task A_commit_without_the_settings_file_gives_the_defaultsAsync()
    {
        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(Root, [Blob("README.md")], Token);

        Assert.False(read.HasProblem);
        Assert.Null(read.Repository.ReadSettingsFile());

        DepsSettingsLoad load = DepsSettings.Load(read.Repository);
        Assert.Null(load.Problem);
        Assert.NotNull(load.Settings);
        Assert.Empty(load.Settings.Deviations);
        Assert.Empty(load.ExcludeProjects);
    }

    [Fact]
    public async Task A_settings_file_that_is_a_symbolic_link_is_the_problem_messageAsync()
    {
        // The link's "content" is the path it points at, and a checkout would follow it: the reader refuses the entry before
        // git runs, and the refusal is the problem of the settings, not a file the loader would read as "no file".
        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(Root, [new GitTreeEntry("120000", GitTreeEntryType.Blob, Oid, 10, SettingsFile)], Token);

        Assert.True(read.HasProblem);
        Assert.Null(read.Repository);
        Assert.Contains(SettingsFile, read.Problem, StringComparison.Ordinal);
        Assert.Contains("is not read as file content", read.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_settings_file_that_is_a_gitlink_is_the_problem_messageAsync()
    {
        // A gitlink under the file's name is no file of the repository either: the same refusal as the link's.
        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(Root, [new GitTreeEntry("160000", GitTreeEntryType.Commit, Oid, Size: null, SettingsFile)], Token);

        Assert.True(read.HasProblem);
        Assert.Null(read.Repository);
        Assert.Contains(SettingsFile, read.Problem, StringComparison.Ordinal);
        Assert.Contains("is not read as file content", read.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_settings_file_that_is_no_blob_is_the_problem_messageAsync()
    {
        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(Root, [new GitTreeEntry("040000", GitTreeEntryType.Tree, Oid, Size: null, SettingsFile)], Token);

        Assert.True(read.HasProblem);
        Assert.Null(read.Repository);
        Assert.Contains(SettingsFile, read.Problem, StringComparison.Ordinal);
        Assert.Contains("not a blob", read.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_settings_file_over_the_cap_is_the_problem_message_that_names_the_capAsync()
    {
        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(Root, [Blob(SettingsFile, SettingsFileCapBytes + 1)], Token);

        Assert.True(read.HasProblem);
        Assert.Null(read.Repository);
        Assert.Contains(SettingsFile, read.Problem, StringComparison.Ordinal);
        Assert.Contains("over the limit of 1048576 bytes", read.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_settings_file_whose_size_is_unknown_is_the_problem_message_that_names_the_capAsync()
    {
        // Git prints no size for an entry that is no blob of the tree; the reader cannot know the blob's size, so it refuses
        // it as one over the cap.
        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(Root, [Blob(SettingsFile, size: null)], Token);

        Assert.True(read.HasProblem);
        Assert.Null(read.Repository);
        Assert.Contains("size unknown, over the limit of 1048576 bytes", read.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_listing_carrying_read_answers_the_paths_the_listing_holdsAsync()
    {
        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(Root, [Blob("src/a.txt"), Blob("docs/rules/b.md")], Token);

        HeadTreeSettingsRepository repository = read.Repository!;
        Assert.True(repository.Exists("src/a.txt"));
        Assert.True(repository.Exists("docs/rules"));
        Assert.False(repository.Exists("src/b.txt"));
        Assert.False(repository.Exists("SRC"));
    }
}
