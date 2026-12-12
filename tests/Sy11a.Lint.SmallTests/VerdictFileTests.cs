using Sy11a.Gate.Verdicts;

namespace Sy11a.Lint.SmallTests;

public sealed class VerdictFileTests : IDisposable
{
    private const string Source = "verdicts.yaml";
    private const string FullHash = "0f3a9c41d2e87b650123456789abcdef0fedcba9876543210abcdef012345678";

    private readonly string _directory = Directory.CreateTempSubdirectory("sy11a-verdictfile-").FullName;

    public static TheoryData<string, string, string> MalformedDocuments()
    {
        TheoryData<string, string, string> data = [];
        data.Add("unknown key", Doc(Entry() + "    note: extra\n"), "entry 1");
        data.Add("missing key", Doc(Entry(reason: null)), "entry 1");
        data.Add("non-scalar sequence", Doc(Entry(reason: "[a, b]")), "entry 1");
        data.Add("non-scalar mapping", Doc(Entry(reason: "{a: b}")), "entry 1");
        data.Add("empty value", Doc(Entry(reason: "\"\"")), "entry 1");
        data.Add("blank value", Doc(Entry(reason: "\"   \"")), "entry 1");
        data.Add("bad date", Doc(Entry(approved: "10/17/2026")), "entry 1");
        data.Add("impossible date", Doc(Entry(approved: "2026-13-45")), "entry 1");
        data.Add("uppercase hash", Doc(Entry(hash: "\"sha256:" + FullHash.ToUpperInvariant() + "\"")), "entry 1");
        data.Add("16-hex hash", Doc(Entry(hash: "\"sha256:0f3a9c41d2e87b65\"")), "entry 1");
        data.Add("63-hex hash", Doc(Entry(hash: "\"sha256:" + FullHash[..63] + "\"")), "entry 1");
        data.Add("65-hex hash", Doc(Entry(hash: "\"sha256:" + FullHash + "0\"")), "entry 1");
        data.Add("hash without prefix", Doc(Entry(hash: "\"" + FullHash + "\"")), "entry 1");
        data.Add("symbol without prefix", Doc(Entry(symbol: "\"Billing.Sync.Pull\"")), "entry 1");
        data.Add("symbol with empty id", Doc(Entry(symbol: "\"M:\"")), "entry 1");
        data.Add("entry is not a mapping", "verdicts:\n  - 5\n", "entry 1");
        data.Add("second entry is bad", Doc(Entry(), Entry(rule: "CA1822", approved: "nope")), "entry 2");
        data.Add("duplicate rule and symbol", Doc(Entry(), Entry()), "entry 2");
        data.Add("duplicate key in one mapping", Doc(Entry() + "    reason: again\n"), string.Empty);
        data.Add("root is a list", "- a\n- b\n", string.Empty);
        data.Add("root is a scalar", "just text\n", string.Empty);
        data.Add("unknown root key", "verdicts: []\nother: 1\n", "other");
        data.Add("missing verdicts key", "other: 1\n", "verdicts");
        data.Add("verdicts is not a list", "verdicts: 5\n", "list");
        data.Add("verdicts is a mapping", "verdicts:\n  a: b\n", "list");
        data.Add("syntax error", "verdicts: [\n", "line");
        return data;
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Parse_AValidFileWithAllFiveKeys_GivesTheEntries()
    {
        IReadOnlyList<VerdictEntry> entries = VerdictFile.Parse(
            Doc(Entry(), Entry(rule: "CA1822", symbol: "\"P:Billing.Sync.Name\"", reason: "\"second, with: a colon\"", approved: "2026-01-02")),
            Source);

        Assert.Equal(2, entries.Count);
        Assert.Equal(new VerdictEntry("VSTHRD002", "M:Billing.Sync.Pull", "sha256:" + FullHash, "the vendor API forces it", new DateOnly(2026, 10, 17)), entries[0]);
        Assert.Equal(new VerdictEntry("CA1822", "P:Billing.Sync.Name", "sha256:" + FullHash, "second, with: a colon", new DateOnly(2026, 1, 2)), entries[1]);
    }

    [Fact]
    public void Parse_QuotedDateAndPlainDate_BothParse()
    {
        IReadOnlyList<VerdictEntry> entries = VerdictFile.Parse(Doc(Entry(approved: "\"2026-10-17\"")), Source);

        Assert.Equal(new DateOnly(2026, 10, 17), Assert.Single(entries).Approved);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n")]
    [InlineData("# only a comment\n")]
    [InlineData("verdicts: []\n")]
    public void Parse_AnEmptyDocumentOrAnEmptyList_GivesNoEntries(string text)
        => Assert.Empty(VerdictFile.Parse(text, Source));

    [Fact]
    public void Parse_VerdictsWithNoValue_IsNotAList()
    {
        VerdictFileException exception = Assert.Throws<VerdictFileException>(() => VerdictFile.Parse("verdicts:\n", Source));

        Assert.Contains("list", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_AMissingFile_GivesNoEntries()
        => Assert.Empty(VerdictFile.Read(Path.Combine(_directory, "nope.yaml")));

    [Fact]
    public async Task Read_AnExistingFile_ParsesItAndNamesTheFileInItsErrorsAsync()
    {
        string good = Path.Combine(_directory, "good.yaml");
        await File.WriteAllTextAsync(good, Doc(Entry()), TestContext.Current.CancellationToken);
        string bad = Path.Combine(_directory, "bad.yaml");
        await File.WriteAllTextAsync(bad, "verdicts: 5\n", TestContext.Current.CancellationToken);

        _ = Assert.Single(VerdictFile.Read(good));
        VerdictFileException exception = Assert.Throws<VerdictFileException>(() => VerdictFile.Read(bad));
        Assert.StartsWith(bad + ":", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(MalformedDocuments))]
    public void Parse_AMalformedDocument_ThrowsAMessageNamingTheSourceAndTheEntry(string description, string text, string expectedFragment)
    {
        VerdictFileException exception = Assert.Throws<VerdictFileException>(() => VerdictFile.Parse(text, Source));

        Assert.True(exception.Message.StartsWith(Source + ":", StringComparison.Ordinal), $"{description}: {exception.Message}");
        Assert.True(exception.Message.Contains(expectedFragment, StringComparison.OrdinalIgnoreCase), $"{description}: {exception.Message}");
    }

    [Fact]
    public void Parse_ASyntaxError_NamesTheLine()
    {
        VerdictFileException exception = Assert.Throws<VerdictFileException>(() => VerdictFile.Parse("verdicts:\n  - rule: a\n  bad: [\n", Source));

        Assert.Matches(@"at line \d+", exception.Message);
    }

    [Fact]
    public void Parse_TheSameRuleOnTwoSymbolsOrTwoRulesOnOneSymbol_IsNotADuplicate()
    {
        IReadOnlyList<VerdictEntry> entries = VerdictFile.Parse(
            Doc(Entry(), Entry(symbol: "\"M:Billing.Sync.Push\""), Entry(rule: "CA1822")),
            Source);

        Assert.Equal(3, entries.Count);
    }

    [Fact]
    public void TryReadWorkspace_NoVerdictsFile_SucceedsWithNoEntries()
    {
        bool read = VerdictFile.TryReadWorkspace(_directory, out IReadOnlyList<VerdictEntry> entries, out string? error);

        Assert.True(read);
        Assert.Empty(entries);
        Assert.Null(error);
    }

    [Fact]
    public async Task TryReadWorkspace_AValidVerdictsFile_GivesItsEntriesAsync()
    {
        string text = Doc(Entry(), Entry(rule: "CA1822"));
        string verdictsPath = await WriteWorkspaceVerdictsAsync(text);

        bool read = VerdictFile.TryReadWorkspace(_directory, out IReadOnlyList<VerdictEntry> entries, out string? error);

        Assert.True(read);
        Assert.Null(error);
        Assert.Equal(2, entries.Count);
        Assert.Equal(VerdictFile.Parse(text, verdictsPath), entries);
    }

    [Fact]
    public async Task TryReadWorkspace_AMalformedVerdictsFile_FailsWithTheErrorAndNoEntriesAsync()
    {
        string verdictsPath = await WriteWorkspaceVerdictsAsync("verdicts: 5\n");
        string expected = Assert.Throws<VerdictFileException>(() => VerdictFile.Read(verdictsPath)).Message;

        bool read = VerdictFile.TryReadWorkspace(_directory, out IReadOnlyList<VerdictEntry> entries, out string? error);

        Assert.False(read);
        Assert.Empty(entries);
        Assert.Equal(expected, error);
        Assert.StartsWith(verdictsPath + ":", error, StringComparison.Ordinal);
    }

    // Writes <ws>/verdicts.yaml into the test's directory, the workspace TryReadWorkspace reads, and returns its path.
    private async Task<string> WriteWorkspaceVerdictsAsync(string text)
    {
        string path = Path.Combine(_directory, "verdicts.yaml");
        await File.WriteAllTextAsync(path, text, TestContext.Current.CancellationToken);
        return path;
    }

    private static string Doc(params string[] entries)
        => "verdicts:\n" + string.Concat(entries);

    // One list entry in the file; a null argument omits the key.
    private static string Entry(
        string? rule = "VSTHRD002",
        string? symbol = "\"M:Billing.Sync.Pull\"",
        string? hash = "\"sha256:" + FullHash + "\"",
        string? reason = "\"the vendor API forces it\"",
        string? approved = "2026-10-17")
    {
        List<string> lines = [];
        AddKey(lines, "rule", rule);
        AddKey(lines, "symbol", symbol);
        AddKey(lines, "bodyHash", hash);
        AddKey(lines, "reason", reason);
        AddKey(lines, "approved", approved);
        lines[0] = "  - " + lines[0].TrimStart();
        return string.Join('\n', lines) + "\n";
    }

    private static void AddKey(List<string> lines, string key, string? value)
    {
        if (value is null)
        {
            return;
        }

        lines.Add($"    {key}: {value}");
    }
}
