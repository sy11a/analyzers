using System.Text;
using Sy11a.Docs.Repository;
using Sy11a.Docs.Cli;
using Sy11a.Gate.Settings;

namespace Sy11a.Docs.Tests;

/// <summary>
/// The settings view over the git index (case 0009 R-005, decision 0010): the loader reads the tracked <c>sy11a-analyzers.json</c> and nothing else.
/// </summary>
public sealed class IndexSettingsRepositoryTests
{
    private const string RaisedBudget = """{"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"claude": 49152}}}""";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<IndexSettingsRepository> ViewAsync(GitFixture fixture)
        => await IndexSettingsRepository.CreateAsync(await fixture.SnapshotAsync(), Token);

    private static SettingsLoadResult Load(IndexSettingsRepository view) => SettingsLoader.Load(view, DocsSettings.Section);

    private static SettingsError AssertRefusal(SettingsLoadResult result, string messagePart)
    {
        Assert.True(result.IsError);
        SettingsError error = Assert.Single(result.Errors);
        Assert.Contains(messagePart, error.Message, StringComparison.Ordinal);
        return error;
    }

    // The view over a repository that tracks the raised budget, after the test changed the disk (with a directory outside the repository at
    // hand). The view holds what it read, so it outlives the repository.
    private static async Task<IndexSettingsRepository> TrackedBlobViewAsync(Action<GitFixture, TempDirectory> alterDisk)
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        using TempDirectory outside = new();
        await fixture.TrackAllAsync("sy11a-analyzers.json=" + RaisedBudget);
        alterDisk(fixture, outside);

        return await ViewAsync(fixture);
    }

    // The view read the tracked blob: the raised budget, loaded without an error.
    private static void AssertTheTrackedBlobIsRead(IndexSettingsRepository view)
    {
        SettingsLoadResult result = Load(view);

        Assert.Equal(RaisedBudget, view.ReadSettingsFile());
        Assert.False(result.IsError);
        Assert.Equal(49152, result.Settings!.GetInt("sessionBudgetBytes.claude"));
    }

    [Fact]
    public async Task ATrackedSettingsFileIsReadAsync()
    {
        IndexSettingsRepository view = await TrackedBlobViewAsync((_, _) => { });

        AssertTheTrackedBlobIsRead(view);
    }

    [Fact]
    public async Task TheTrackedTextIsTheOneTheLoaderReadsEvenWhenTheDiskFileIsEditedOrGoneAsync()
    {
        IndexSettingsRepository view = await TrackedBlobViewAsync((fixture, _) => File.Delete(Path.Combine(fixture.Root, "sy11a-analyzers.json")));

        AssertTheTrackedBlobIsRead(view);
    }

    [Fact]
    public async Task AnUntrackedSettingsFileGivesTheDefaultsAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("README.md=readme");
        _ = fixture.Write("sy11a-analyzers.json", RaisedBudget);

        IndexSettingsRepository view = await ViewAsync(fixture);
        SettingsLoadResult result = Load(view);

        Assert.Null(view.ReadSettingsFile());
        Assert.False(result.IsError);
        Assert.Equal(32768, result.Settings!.GetInt("sessionBudgetBytes.claude"));
        Assert.Empty(result.Settings.Deviations);
    }

    [Fact]
    public async Task AnIgnoredSettingsFileGivesTheDefaultsAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        _ = fixture.Write(".gitignore", "sy11a-analyzers.json\n");
        _ = fixture.Write("sy11a-analyzers.json", RaisedBudget);

        Assert.Null((await ViewAsync(fixture)).ReadSettingsFile());
    }

    [Fact]
    public async Task ASettingsFileThatIsATrackedSymlinkIsRefusedAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        _ = await fixture.TrackAsAsync("120000", "sy11a-analyzers.json", "../outside.json");
        _ = fixture.Write("sy11a-analyzers.json", RaisedBudget);

        IndexSettingsRepository view = await ViewAsync(fixture);

        _ = Assert.Throws<InvalidDataException>(() => view.ReadSettingsFile());
        Assert.Equal("$", AssertRefusal(Load(view), "symbolic link").Path);
    }

    [Fact]
    public async Task ASettingsFileThatIsNotARegularFileIsRefusedAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        _ = await fixture.GitAsync("update-index", "--add", "--cacheinfo", "160000,e69de29bb2d1d6434b8b29ae775ad8c2e48c5391,sy11a-analyzers.json");

        _ = AssertRefusal(Load(await ViewAsync(fixture)), "not a regular file");
    }

    [Fact]
    public async Task AnExecutableSettingsFileIsStillARegularFileAsync()
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        _ = await fixture.TrackAsAsync("100755", "sy11a-analyzers.json", RaisedBudget);
        _ = fixture.Write("sy11a-analyzers.json", RaisedBudget);

        Assert.False(Load(await ViewAsync(fixture)).IsError);
    }

    // The settings file is UTF-8 in every gate (#844): a BOM of another encoding is a settings problem here
    // too. The view decodes the tracked bytes through the decode the Gate layer keeps, so the refusal names
    // the encoding with the same words every gate gives, in the class every settings problem of this gate
    // has (SY-SETTINGS).
    public static IEnumerable<TheoryDataRow<string, string>> ABomOfAnotherEncodingIsASettingsProblemThroughTheDocsGateRows()
    {
        yield return new TheoryDataRow<string, string>("utf-16-le", "UTF-16") { TestDisplayName = "a UTF-16 LE BOM (FF FE) is a settings problem through the docs gate" };
        yield return new TheoryDataRow<string, string>("utf-16-be", "UTF-16") { TestDisplayName = "a UTF-16 BE BOM (FE FF) is a settings problem through the docs gate" };
        yield return new TheoryDataRow<string, string>("utf-32-le", "UTF-32") { TestDisplayName = "a UTF-32 BOM (FF FE 00 00) is a settings problem through the docs gate" };
        yield return new TheoryDataRow<string, string>("utf-32-be", "UTF-32") { TestDisplayName = "a UTF-32 BE BOM (00 00 FE FF) is a settings problem through the docs gate" };
    }

    [Theory]
    [MemberData(nameof(ABomOfAnotherEncodingIsASettingsProblemThroughTheDocsGateRows))]
    public async Task ABomOfAnotherEncodingIsASettingsProblemThroughTheDocsGateAsync(string encodingName, string name)
    {
        Encoding encoding = encodingName switch
        {
            "utf-16-le" => Encoding.Unicode,
            "utf-16-be" => Encoding.BigEndianUnicode,
            "utf-32-le" => Encoding.UTF32,
            "utf-32-be" => new UTF32Encoding(bigEndian: true, byteOrderMark: true),
            _ => throw new ArgumentException("unknown encoding " + encodingName, nameof(encodingName)),
        };
        using GitFixture fixture = await GitFixture.CreateAsync();
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(RaisedBudget)];
        await File.WriteAllBytesAsync(Path.Combine(fixture.Root, SettingsFile.FileName), bytes, Token);
        _ = await fixture.GitAsync("add", "--", SettingsFile.FileName);

        SettingsLoadResult result = Load(await ViewAsync(fixture));

        Assert.True(result.IsError);
        SettingsError error = Assert.Single(result.Errors);
        Assert.Equal("$", error.Path);
        Assert.Contains("is not UTF-8 (its first bytes are a " + name + " BOM); save it as UTF-8", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Sy11a-Analyzers.json")]
    [InlineData("SY11A-ANALYZERS.JSON")]
    [InlineData("docs/sy11a-analyzers.json")]
    public async Task OnlyTheExactNameAtTheRootIsTheSettingsFileAsync(string tracked)
    {
        using GitFixture fixture = await GitFixture.CreateAsync();
        await fixture.TrackAllAsync(tracked + "=" + RaisedBudget);

        Assert.Null((await ViewAsync(fixture)).ReadSettingsFile());
    }

    [Fact]
    public async Task ExistsAnswersFromTheIndexAndComparesCaseSensitivelyAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/Reference/Page.md=page");
        _ = fixture.Write("docs/untracked.md", "untracked");
        _ = fixture.Write("elsewhere/other.md", "untracked");

        IndexSettingsRepository view = await ViewAsync(fixture);

        Assert.All(["docs/Reference/Page.md", "docs/Reference", "docs"], path => Assert.True(view.Exists(path)));
        Assert.All(
            ["docs/reference/page.md", "docs/reference", "Docs", "docs/untracked.md", "elsewhere", "elsewhere/other.md"],
            path => Assert.False(view.Exists(path)));
    }

    [Fact]
    public async Task AKnowledgeRootSettingMustNameATrackedPathAsync()
    {
        using GitFixture fixture = await GitFixture.CreateTrackingAsync("docs/okf/index.md=index", """sy11a-analyzers.json={"schemaVersion": 1, "docs": {"knowledgeRoot": "docs/okf"}}""");
        _ = fixture.Write("untracked/page.md", "untracked");

        SettingsLoadResult tracked = Load(await ViewAsync(fixture));
        Assert.False(tracked.IsError);
        Assert.Equal("docs/okf", tracked.Settings!.GetPath("knowledgeRoot"));

        await fixture.TrackAllAsync("""sy11a-analyzers.json={"schemaVersion": 1, "docs": {"knowledgeRoot": "untracked"}}""");
        Assert.Equal("docs.knowledgeRoot", Assert.Single(Load(await ViewAsync(fixture)).Errors).Path);
    }

    [Fact]
    public async Task AnUnreadableSettingsFileIsReadFromTheBlobAsync()
    {
        // Round 4: a working tree file that cannot be read falls back to the blob of the index, so it is no refusal.
        IndexSettingsRepository view = await TrackedBlobViewAsync((fixture, _) =>
            Assert.SkipUnless(TestLinks.MakeUnreadable(Path.Combine(fixture.Root, "sy11a-analyzers.json")), "a file with mode 000 is still readable here (root, Windows or no file modes)"));

        AssertTheTrackedBlobIsRead(view);
    }

    [Fact]
    public async Task ASettingsFileReplacedByALinkIsReadFromTheBlobNeverFromOutsideAsync()
    {
        IndexSettingsRepository view = await TrackedBlobViewAsync((fixture, outside) =>
        {
            string outsideSettings = outside.WriteFile("other.json", """{"schemaVersion": 1, "docs": {"sessionBudgetBytes": {"claude": 50000}}}""");
            TestLinks.ReplaceFileWithLink(Path.Combine(fixture.Root, "sy11a-analyzers.json"), outsideSettings);
        });

        AssertTheTrackedBlobIsRead(view);
    }

    [Fact]
    public async Task ASettingsFileReplacedByADanglingLinkIsReadFromTheBlobAsync()
    {
        IndexSettingsRepository view = await TrackedBlobViewAsync((fixture, outside) => TestLinks.ReplaceFileWithLink(Path.Combine(fixture.Root, "sy11a-analyzers.json"), outside.Combine("gone.json")));

        AssertTheTrackedBlobIsRead(view);
    }
}
