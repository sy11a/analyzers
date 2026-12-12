using Sy11a.Gate.GitProcess;
using Sy11a.Gate.Settings;
using Sy11a.Git.Settings;

namespace Sy11a.Git.SmallTests.Settings;

/// <summary>
/// The view of the head commit the settings are read through (0010 R-020, issue #975): the settings file as the commit holds it
/// and the paths the commit tracks. The reader lives in the gate now and reads the tree through its own object reads, so the
/// view is built here from the listing the caller holds - the entries of a tree, in memory.
/// </summary>
public sealed class HeadTreeSettingsRepositoryTests
{
    // The object id of an entry that is never read: the view reads the blob of the settings file only, and a tree that holds
    // no settings file is read at all.
    private const string Oid = "0123456789abcdef0123456789abcdef01234567";

    private const string SettingsFile = "sy11a-analyzers.json";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static GitTreeEntry Blob(string path) => new("100644", GitTreeEntryType.Blob, Oid, 10, path);

    /// <summary>
    /// The view of a tree that holds the given paths, read through the listing the caller holds.
    /// </summary>
    private static async Task<HeadTreeSettingsRepository> ViewAsync(params string[] trackedFiles)
    {
        IReadOnlyList<GitTreeEntry> entries = [.. trackedFiles.Select(static path => Blob(path))];
        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(TestRepositoryRoot.None, entries, Token);
        Assert.False(read.HasProblem, read.Problem);
        return read.Repository;
    }

    [Fact]
    public async Task A_commit_without_the_settings_file_gives_nullAsync()
    {
        HeadTreeSettingsRepository repository = await ViewAsync("README.md");

        Assert.Null(repository.ReadSettingsFile());
    }

    [Theory]
    [InlineData("src/a.txt")]
    [InlineData("src")]
    [InlineData("docs/rules")]
    [InlineData("docs")]
    public async Task A_tracked_file_and_its_directory_prefixes_existAsync(string path)
    {
        HeadTreeSettingsRepository repository = await ViewAsync("src/a.txt", "docs/rules/b.md");

        Assert.True(repository.Exists(path));
    }

    [Theory]
    [InlineData("src/b.txt")]
    [InlineData("sr")]
    [InlineData("docs/rul")]
    [InlineData("src/a.txt/x")]
    [InlineData("SRC")]
    [InlineData("")]
    public async Task An_untracked_partial_or_differently_cased_path_does_not_existAsync(string path)
    {
        HeadTreeSettingsRepository repository = await ViewAsync("src/a.txt", "docs/rules/b.md");

        Assert.False(repository.Exists(path));
    }

    [Theory]
    [InlineData(".release-please/config.json")]
    [InlineData("release-please-config.json")]
    public async Task Both_release_please_config_paths_are_detected_through_the_viewAsync(string configPath)
    {
        HeadTreeSettingsRepository repository = await ViewAsync(configPath);

        GitSettingsLoad load = GitSettings.Load(repository);

        Assert.Null(load.Problem);
        Assert.True(load.ReleasePlease);
    }

    [Fact]
    public async Task A_partial_release_please_name_is_not_a_configAsync()
    {
        HeadTreeSettingsRepository repository = await ViewAsync(".release-please/other.json");

        Assert.False(repository.Exists(".release-pl"));
        Assert.False(GitSettings.Load(repository).ReleasePlease);
    }

    [Fact]
    public async Task A_head_without_the_settings_file_gives_the_defaultsAsync()
    {
        // A localised git fails on a missing path with a message the reader cannot tell from any other failure: the view
        // never asks for a file the tree does not hold, so the absence is the defaults and not a failure.
        HeadTreeSettingsRepository repository = await ViewAsync("README.md");

        GitSettingsLoad load = GitSettings.Load(repository);

        Assert.Null(repository.ReadSettingsFile());
        Assert.Null(load.Problem);
        Assert.NotNull(load.Settings);
        Assert.Empty(load.Settings.Deviations);
        Assert.False(load.ReleasePlease);
    }

    [Fact]
    public async Task A_tree_that_holds_the_settings_file_as_a_link_is_a_refusal_and_not_a_fileAsync()
    {
        // The link's "content" is the path it points at, and a checkout would follow it: the reader refuses it before git
        // runs, and the refusal is the problem of the settings.
        IReadOnlyList<GitTreeEntry> entries = [new GitTreeEntry("120000", GitTreeEntryType.Blob, Oid, 10, SettingsFile)];

        HeadTreeSettingsResult read = await HeadTreeSettingsRepository
            .ReadAsync(TestRepositoryRoot.None, entries, Token);

        Assert.True(read.HasProblem);
        Assert.Null(read.Repository);
        Assert.Contains("is not read as file content", read.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_link_under_another_name_is_a_tracked_path_and_not_a_refusalAsync()
    {
        // Only the settings file's own entry is judged by the read: a link under any other name is a path the commit tracks.
        HeadTreeSettingsRepository repository = await ViewAsync("docs/link.md");

        Assert.True(repository.Exists("docs/link.md"));
    }
}
