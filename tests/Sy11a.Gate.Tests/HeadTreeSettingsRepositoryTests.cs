using System.Text;
using Sy11a.Gate.GitProcess;
using Sy11a.Gate.Settings;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The entries-carrying read of the head-tree settings view (issue #975): the view of one commit, answered from the listing the
/// caller holds. The listing is held to the shared tree-listing rules before anything walks it - the prefix walk of the directories
/// above it would grow with the square of a hostile path - and the refusal names the listing the caller handed over, so the two
/// reads of the view (the one that lists the commit and the one that answers from a listing) each say which listing they are about.
/// Pure: the blob of the settings file is read only for a listing that holds no hostile path.
///
/// The settings file of the commit is UTF-8 in every gate (#844): a BOM of another encoding is a refusal that names the encoding it
/// found, and the bytes of the blob are decoded by the shared decode of the Gate layer.
/// </summary>
public sealed class HeadTreeSettingsRepositoryTests
{
    // The object id of an entry that is never read: the view reads the blob of the settings file only, and a listing that is
    // refused is never read at all.
    private const string Oid = "0123456789abcdef0123456789abcdef01234567";

    // The root of a repository no read of git objects reaches: every refusal here happens before git runs.
    private static string Root => Path.Combine(Path.GetTempPath(), "sy11a-gate-no-repository");

    // The text of a settings file: the envelope of the file, which the decode of its bytes does not care about.
    private const string SettingsJson = "{\"schemaVersion\": 1}";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The problem the read answers with, for a listing that holds the given path.
    private static async Task<string?> ProblemOfAsync(string path)
    {
        GitTreeEntry entry = new("100644", GitTreeEntryType.Blob, Oid, 10, path);

        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(Root, [entry], Token);

        return read.Problem;
    }

    [Fact]
    public async Task ReadAsync_APathOf4097CharactersInTheListing_IsRefusedWithTheSubjectOfTheListingAsync()
    {
        string? problem = await ProblemOfAsync(new string('x', 4097));

        Assert.NotNull(problem);
        Assert.StartsWith("the listing lists a path of 4097 characters", problem, StringComparison.Ordinal);
        Assert.Contains("past the cap of 4096", problem, StringComparison.Ordinal);

        // The subject of the read that lists the commit ("the commit's tree") and the subject of the head read of the deps gate
        // ("the head tree") are the words of the other readers: a message of this read must not borrow them.
        Assert.DoesNotContain("the commit's tree", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("the head tree", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAsync_APathOf129SegmentsInTheListing_IsRefusedWithTheDepthAndTheCapAsync()
    {
        // The whole message of the depth: the number of segments, the cap they are past and the path itself.
        string path = string.Join('/', Enumerable.Repeat("a", 129));

        string? problem = await ProblemOfAsync(path);

        Assert.NotNull(problem);
        Assert.Equal("the listing lists a path 129 segments deep, past the cap of 128: '" + path + "'", problem);
    }

    [Fact]
    public async Task ReadAsync_AListingWithinTheCaps_IsReadAndNotRefusedAsync()
    {
        // The caps are the only reason a listing is refused here: a listing of paths within them is read as it is.
        GitTreeEntry longPath = new("100644", GitTreeEntryType.Blob, Oid, 10, new string('x', 4096));
        GitTreeEntry deepPath = new("100644", GitTreeEntryType.Blob, Oid, 10, string.Join('/', Enumerable.Repeat("a", 128)));

        HeadTreeSettingsResult read = await HeadTreeSettingsRepository.ReadAsync(Root, [longPath, deepPath], Token);

        Assert.False(read.HasProblem, read.Problem);
        Assert.NotNull(read.Repository);
    }

    // The settings file of a commit is UTF-8 in every gate (#844): a BOM of another encoding is a refusal that names the encoding
    // it found, with the path of the file in the tree in front of the words.
    public static IEnumerable<TheoryDataRow<string, string>> ABomOfAnotherEncoding_IsARefusalNamingItRows()
    {
        yield return new TheoryDataRow<string, string>("utf-16-le", "UTF-16") { TestDisplayName = "a UTF-16 LE BOM (FF FE) is a refusal naming UTF-16" };
        yield return new TheoryDataRow<string, string>("utf-16-be", "UTF-16") { TestDisplayName = "a UTF-16 BE BOM (FE FF) is a refusal naming UTF-16" };
        yield return new TheoryDataRow<string, string>("utf-32-le", "UTF-32") { TestDisplayName = "a UTF-32 BOM (FF FE 00 00) is a refusal naming UTF-32" };
        yield return new TheoryDataRow<string, string>("utf-32-be", "UTF-32") { TestDisplayName = "a UTF-32 BE BOM (00 00 FE FF) is a refusal naming UTF-32" };
    }

    [Theory]
    [MemberData(nameof(ABomOfAnotherEncoding_IsARefusalNamingItRows))]
    public void ABomOfAnotherEncoding_IsARefusalNamingIt(string encodingName, string name)
    {
        Encoding encoding = EncodingOf(encodingName);
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(SettingsJson)];

        Assert.False(HeadTreeSettingsRepository.TryDecodeSettingsFile(bytes, out string? text, out string? refusal));
        Assert.Null(text);
        Assert.Equal(
            SettingsFile.FileName + " is not UTF-8 (its first bytes are a " + name + " BOM); save it as UTF-8",
            refusal);
    }

    [Fact]
    public void AUtf8Bom_IsStillRead()
    {
        byte[] bytes = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(SettingsJson)];

        Assert.True(HeadTreeSettingsRepository.TryDecodeSettingsFile(bytes, out string? text, out string? refusal));
        Assert.Null(refusal);
        Assert.Equal(SettingsJson, text);
    }

    private static Encoding EncodingOf(string name)
    {
        return name switch
        {
            "utf-16-le" => Encoding.Unicode,
            "utf-16-be" => Encoding.BigEndianUnicode,
            "utf-32-le" => Encoding.UTF32,
            "utf-32-be" => new UTF32Encoding(bigEndian: true, byteOrderMark: true),
            _ => throw new ArgumentException("unknown encoding " + name, nameof(name)),
        };
    }
}
