using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The pairing of the signal files of a change (0010 R-052, #757, #764): which base path a head path is read against when the
/// base has more than one deleted candidate.
/// </summary>
public sealed class SignalFilePairingTests
{
    private const string BaseSha = "base";
    private const string HeadSha = "head";
    private const string HeadPath = "config/rules.json";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The texts git holds: the head file at the head, and each of the base paths at the base.
    private static SignalTexts Texts(string[] basePaths)
    {
        Dictionary<string, string> files = new(StringComparer.Ordinal) { [HeadSha + ":" + HeadPath] = "[]" };
        foreach (string path in basePaths)
        {
            files[BaseSha + ":" + path] = "[]";
        }

        FakeGitReader git = new() { Files = files };
        return new(git, BaseSha, HeadSha, new HashSet<string>(StringComparer.Ordinal) { HeadPath });
    }

    // The change: the head file added, each of the deleted paths deleted.
    private static List<ChangedPath> Changed(string[] deleted)
        => [new(HeadPath, 'A'), .. deleted.Select(static path => new ChangedPath(path, 'D'))];

    [Fact]
    public async Task One_deleted_candidate_is_the_base_whatever_its_nameAsync()
    {
        string[] basePaths = ["old/other.json"];

        IReadOnlyList<SignalFile> files = await SignalFilePairing.CheckedFilesAsync(Texts(basePaths), [HeadPath], basePaths, Changed(["old/other.json"]), Token);

        Assert.Equal([new SignalFile("old/other.json", HeadPath)], files);
    }

    [Fact]
    public async Task Of_two_deleted_candidates_the_one_with_the_file_name_of_the_head_path_is_the_baseAsync()
    {
        string[] basePaths = ["old/rules.json", "old/other.json"];

        IReadOnlyList<SignalFile> files = await SignalFilePairing.CheckedFilesAsync(Texts(basePaths), [HeadPath], basePaths, Changed(["old/rules.json", "old/other.json"]), Token);

        Assert.Contains(new SignalFile("old/rules.json", HeadPath), files);
        Assert.Contains(new SignalFile("old/other.json", "old/other.json"), files);
        Assert.Equal(2, files.Count);
    }

    [Fact]
    public async Task Of_two_deleted_candidates_none_with_the_file_name_leave_the_base_unknown_and_both_are_checked_aloneAsync()
    {
        string[] basePaths = ["old/a.json", "old/b.json"];

        IReadOnlyList<SignalFile> files = await SignalFilePairing.CheckedFilesAsync(Texts(basePaths), [HeadPath], basePaths, Changed(["old/a.json", "old/b.json"]), Token);

        Assert.Contains(new SignalFile(BasePath: null, HeadPath), files);
        Assert.Contains(new SignalFile("old/a.json", "old/a.json"), files);
        Assert.Contains(new SignalFile("old/b.json", "old/b.json"), files);
        Assert.Equal(3, files.Count);
    }

    [Fact]
    public async Task Two_deleted_candidates_that_both_have_the_file_name_leave_the_base_unknownAsync()
    {
        string[] basePaths = ["old/rules.json", "older/rules.json"];

        IReadOnlyList<SignalFile> files = await SignalFilePairing.CheckedFilesAsync(Texts(basePaths), [HeadPath], basePaths, Changed(["old/rules.json", "older/rules.json"]), Token);

        Assert.Contains(new SignalFile(BasePath: null, HeadPath), files);
        Assert.Equal(3, files.Count);
    }

    [Fact]
    public async Task A_head_path_with_no_candidate_is_paired_with_the_one_deleted_file_of_its_nameAsync()
    {
        // The base list does not name the deleted file, so it is no candidate of the first step.
        string[] basePaths = [];

        IReadOnlyList<SignalFile> files = await SignalFilePairing.CheckedFilesAsync(Texts(basePaths), [HeadPath], basePaths, Changed(["gone/rules.json", "gone/other.json"]), Token);

        Assert.Equal([new SignalFile("gone/rules.json", HeadPath)], files);
    }

    [Fact]
    public async Task A_head_path_with_no_candidate_and_two_deleted_files_of_its_name_has_an_unknown_baseAsync()
    {
        string[] basePaths = [];

        IReadOnlyList<SignalFile> files = await SignalFilePairing.CheckedFilesAsync(Texts(basePaths), [HeadPath], basePaths, Changed(["a/rules.json", "b/rules.json"]), Token);

        Assert.Equal([new SignalFile(BasePath: null, HeadPath)], files);
    }
}
