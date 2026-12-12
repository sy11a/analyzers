using Sy11a.Gate.GitProcess;
using Sy11a.Opsec.Inputs;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// The index a commit hands its hook, in process (M1 of the review of #1300/#1305, n7 of the review of #1307): the load reads
/// GIT_INDEX_FILE from the gate's own environment, resolves a relative word against the current directory, and honours it
/// only when it names a regular file - not a link, not a directory, not missing - whose real path lies inside the repository's
/// git directory or its common one; every other value is a GitReadException that names the reason and never the value. The
/// index load (ScanLoad) hands the honoured index to its git children in either mode. The variable and the current directory
/// are process wide, so the rows share the process-state collection; the scope puts them back. Every value is synthetic.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class InheritedIndexTests : IDisposable
{
    private const string Refusal = "the inherited GIT_INDEX_FILE is refused: ";

    private readonly ProcessStateScope _state = new(InheritedIndex.VariableName);

    private readonly string _base = RealPath.Of(Directory.CreateTempSubdirectory("sy11a-opsec-index-").FullName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _state.Dispose();
        try
        {
            Directory.Delete(_base, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // A repository with one commit (README.md) and a second index, .git/alt-index, that holds the commit's tree plus a staged
    // keys.txt the default index does not hold: a read of the default index sees README.md alone.
    private async Task<string> RepositoryAsync(string name = "repo")
    {
        string repository = await RealGit.InitAsync(_base, name, Token);
        RealGit.Write(repository, "README.md", "a clean readme\n");
        _ = await RealGit.CommitAllAsync(repository, Token, "root");
        Dictionary<string, string> alternate = new(StringComparer.Ordinal)
        {
            [InheritedIndex.VariableName] = Path.Combine(repository, ".git", "alt-index"),
        };
        (int readExit, _, string readError) = await RealGit.TryRunAsync(repository, alternate, Token, "read-tree", "HEAD");
        Assert.True(readExit is 0, readError);
        RealGit.Write(repository, "keys.txt", "zzq synthetic content\n");
        (int addExit, _, string addError) = await RealGit.TryRunAsync(repository, alternate, Token, "add", "--", "keys.txt");
        Assert.True(addExit is 0, addError);
        return repository;
    }

    private static async Task<string?> ResolveAsync(string repository, string? value)
    {
        Environment.SetEnvironmentVariable(InheritedIndex.VariableName, value);
        string? resolved = await InheritedIndex.ResolveAsync(repository, Token);

        // An honoured index is always a regular file that exists, named by its real path.
        Assert.True(resolved is null || (File.Exists(resolved) && Path.IsPathFullyQualified(resolved)), "an honoured index is an existing file: " + resolved);
        return resolved;
    }

    // The refusal of a value: the shared git-read failure, with the reason the row names and never the value itself.
    private async Task<string> RefusedAsync(string repository, string value, string reason)
    {
        GitReadException refused = await Assert.ThrowsAsync<GitReadException>(async () => await ResolveAsync(repository, value));

        Assert.StartsWith(Refusal + reason, refused.Message, StringComparison.Ordinal);
        Assert.EndsWith("never the default index behind one", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_base, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("zzqindex", refused.Message, StringComparison.Ordinal);
        return refused.Message;
    }

    [Fact]
    public async Task No_inherited_value_is_no_index_and_starts_no_gitAsync()
    {
        // The root is no repository: a load that probed git here would throw, so null proves no probe ran.
        string notARepository = Directory.CreateDirectory(Path.Combine(_base, "plain")).FullName;

        Assert.Null(await ResolveAsync(notARepository, value: null));
    }

    [Theory]
    [InlineData("index")]
    [InlineData("alt-index")]
    public async Task An_absolute_index_inside_the_git_dir_is_honoured_as_its_real_pathAsync(string name)
    {
        string repository = await RepositoryAsync();
        string index = Path.Combine(repository, ".git", name);

        Assert.Equal(index, await ResolveAsync(repository, index));
    }

    [Fact]
    public async Task A_relative_index_is_resolved_against_the_current_directory_the_way_git_resolves_itAsync()
    {
        // git 2.38+ hands the plain commit's hook `.git/next-index-<pid>.lock`, relative to the top of the work tree.
        string repository = await RepositoryAsync();
        string lockFile = Path.Combine(repository, ".git", "next-index-4242.lock");
        File.Copy(Path.Combine(repository, ".git", "alt-index"), lockFile);
        Directory.SetCurrentDirectory(repository);

        Assert.Equal(lockFile, await ResolveAsync(repository, Path.Combine(".git", "next-index-4242.lock")));
    }

    [Fact]
    public async Task An_index_named_through_a_linked_directory_is_honoured_as_the_real_index_it_reachesAsync()
    {
        // A link on the way is no refusal: the containment compares the real paths, and the answer is the real one.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixture creates a POSIX symbolic link");
        string repository = await RepositoryAsync();
        string link = Path.Combine(_base, "gitdir-link");
        _ = Directory.CreateSymbolicLink(link, Path.Combine(repository, ".git"));

        Assert.Equal(Path.Combine(repository, ".git", "alt-index"), await ResolveAsync(repository, Path.Combine(link, "alt-index")));
    }

    [Fact]
    public async Task A_linked_work_tree_honours_its_own_index_and_an_index_of_the_common_dirAsync()
    {
        // `rev-parse --git-dir --git-common-dir` answers the worktree's own git dir first and the common one second: the
        // worktree's index lies in the first, an index of the main .git only in the second.
        string repository = await RepositoryAsync();
        string worktree = Path.Combine(_base, "linked");
        _ = await RealGit.RunAsync(repository, Token, "worktree", "add", "--quiet", "--detach", worktree);
        string ownIndex = Path.Combine(repository, ".git", "worktrees", "linked", "index");
        Assert.True(File.Exists(ownIndex), "the linked work tree keeps its index under its own git dir");

        Assert.Equal(ownIndex, await ResolveAsync(worktree, ownIndex));
        Assert.Equal(Path.Combine(repository, ".git", "alt-index"), await ResolveAsync(worktree, Path.Combine(repository, ".git", "alt-index")));
    }

    [Theory]
    // A copy of a valid index beside the repository, one in another repository's git dir, and one in the work tree beside
    // the git dir: the work tree is the repository's content, so the containment is the git dir's, not the root's.
    [InlineData("beside the repository")]
    [InlineData("another repository's git dir")]
    [InlineData("the work tree")]
    public async Task A_valid_index_outside_the_repositorys_git_dir_is_refusedAsync(string placement)
    {
        string repository = await RepositoryAsync();
        string named = placement switch
        {
            "beside the repository" => Path.Combine(_base, "zzqindex"),
            "the work tree" => Path.Combine(repository, "zzqindex"),
            _ => Path.Combine(await RepositoryAsync("foreign"), ".git", "zzqindex"),
        };
        File.Copy(Path.Combine(repository, ".git", "alt-index"), named);

        _ = await RefusedAsync(repository, named, "the file it names lies outside the repository's git directory");
    }

    [Fact]
    public async Task A_missing_index_is_refused_and_never_falls_back_to_the_defaultAsync()
    {
        string repository = await RepositoryAsync();

        _ = await RefusedAsync(repository, Path.Combine(repository, ".git", "zzqindex"), "the file it names does not exist");
    }

    [Fact]
    public async Task A_directory_is_refused_as_no_regular_fileAsync()
    {
        string repository = await RepositoryAsync();

        _ = await RefusedAsync(repository, Path.Combine(repository, ".git", "refs"), "the path it names is a directory, not a regular file");
    }

    [Theory]
    [InlineData("to the default index")]
    [InlineData("dangling")]
    public async Task A_link_at_the_named_place_is_refused_whichever_target_it_namesAsync(string target)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixture creates a POSIX symbolic link");
        string repository = await RepositoryAsync();
        string link = Path.Combine(repository, ".git", "zzqindex");
        _ = File.CreateSymbolicLink(link, target is "dangling" ? Path.Combine(repository, ".git", "gone") : Path.Combine(repository, ".git", "index"));

        _ = await RefusedAsync(repository, link, "the file it names is a link, not a regular file");
    }

    [Fact]
    public async Task A_link_cycle_is_refused_as_unresolvableAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixture creates a POSIX symbolic link");
        string repository = await RepositoryAsync();
        string first = Path.Combine(repository, ".git", "zzqindex");
        string second = Path.Combine(repository, ".git", "zzqindex-2");
        _ = File.CreateSymbolicLink(first, second);
        _ = File.CreateSymbolicLink(second, first);

        string message = await RefusedAsync(repository, first, "the path it names cannot be resolved (");

        Assert.Contains("a link cycle", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_root_git_names_no_repository_for_is_the_bounded_reads_own_refusal_never_a_grantAsync()
    {
        // The containment asks git; a git that cannot answer refuses the read instead of letting the index through.
        string repository = await RepositoryAsync();
        string notARepository = Directory.CreateDirectory(Path.Combine(_base, "plain")).FullName;

        GitReadException refused = await Assert.ThrowsAsync<GitReadException>(
            async () => await ResolveAsync(notARepository, Path.Combine(repository, ".git", "alt-index")));

        Assert.Contains("git rev-parse --git-dir --git-common-dir failed", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "keys.txt")]
    [InlineData(false, "README.md keys.txt")]
    public async Task The_index_load_reads_the_honoured_index_in_either_modeAsync(bool staged, string expected)
    {
        string repository = await RepositoryAsync();
        Environment.SetEnvironmentVariable(InheritedIndex.VariableName, Path.Combine(repository, ".git", "alt-index"));

        ScanLoad.Outcome load = await ScanLoad.LoadAsync(repository, staged, Token);

        Assert.Equal(expected, string.Join(' ', load.Set.Blobs.Select(static entry => entry.Path)));
        Assert.Equal(["README.md", "keys.txt"], load.Index.Select(static entry => entry.Path), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "README.md")]
    public async Task Without_an_inherited_index_the_index_load_reads_the_default_indexAsync(bool staged, string expected)
    {
        string repository = await RepositoryAsync();
        Environment.SetEnvironmentVariable(InheritedIndex.VariableName, value: null);

        ScanLoad.Outcome load = await ScanLoad.LoadAsync(repository, staged, Token);

        Assert.Equal(expected, string.Join(' ', load.Set.Blobs.Select(static entry => entry.Path)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_index_load_refuses_an_invalid_inherited_index_instead_of_reading_the_defaultAsync(bool staged)
    {
        string repository = await RepositoryAsync();
        Environment.SetEnvironmentVariable(InheritedIndex.VariableName, Path.Combine(repository, ".git", "zzqindex"));

        GitReadException refused = await Assert.ThrowsAsync<GitReadException>(async () => await ScanLoad.LoadAsync(repository, staged, Token));

        Assert.StartsWith(Refusal + "the file it names does not exist", refused.Message, StringComparison.Ordinal);
    }
}
