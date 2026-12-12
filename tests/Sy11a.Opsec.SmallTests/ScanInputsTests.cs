using System.Text;
using Sy11a.Gate;
using Sy11a.Gate.GitProcess;
using Sy11a.Opsec.Cli;
using Sy11a.Opsec.Inputs;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The pure pieces of a scan (case 0013 R-002, R-003, R-012): the mode check of the command line, the <c>ls-files -s -z</c>
/// records as index entries, and the text-or-binary judgement of one blob.
/// </summary>
public sealed class ScanInputsTests
{
    private const string Oid = "0123456789abcdef0123456789abcdef01234567";

    private const string Command = "git ls-files -s -z";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Neither_or_both_modes_is_the_usage_problem(bool staged, bool full)
    {
        ToolProblem? problem = CheckOptionValidation.Validate(staged, full);

        Assert.NotNull(problem);
        Assert.Equal("SYO-USAGE", problem.Id);
        Assert.Contains("exactly one of --staged and --full", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false, "staged")]
    [InlineData(false, true, "full")]
    public void Exactly_one_mode_is_no_problem_and_names_the_mode(bool staged, bool full, string mode)
    {
        Assert.Null(CheckOptionValidation.Validate(staged, full));
        Assert.Equal(mode, new CheckOptions(staged, Output: null, RepositoryRoot: null).Mode);
    }

    [Fact]
    public void The_index_records_are_read_with_mode_oid_stage_and_path()
    {
        string sha256 = new('a', 64);
        string output = $"100644 {Oid} 0\tsrc/a b.txt\0100755 {Oid} 0\trun.sh\0120000 {Oid} 0\tlink\0160000 {Oid} 0\tsub\0100644 {sha256} 2\tmerge.txt\0";

        IReadOnlyList<IndexEntry> entries = IndexEntries.Parse(output, Command);

        Assert.Equal(
            [
                new IndexEntry("100644", Oid, 0, "src/a b.txt"),
                new IndexEntry("100755", Oid, 0, "run.sh"),
                new IndexEntry("120000", Oid, 0, "link"),
                new IndexEntry("160000", Oid, 0, "sub"),
                new IndexEntry("100644", sha256, 2, "merge.txt"),
            ],
            entries);
        Assert.Equal([false, false, true, false, false], entries.Select(static entry => entry.IsSymbolicLink));
        Assert.Equal([false, false, false, true, false], entries.Select(static entry => entry.IsGitlink));
    }

    [Fact]
    public void An_empty_listing_is_no_entry()
        => Assert.Empty(IndexEntries.Parse(string.Empty, Command));

    [Fact]
    public void A_path_with_a_tab_keeps_everything_after_the_first_tab()
    {
        IndexEntry entry = Assert.Single(IndexEntries.Parse($"100644 {Oid} 0\ta\tb\0", Command));

        Assert.Equal("a\tb", entry.Path);
    }

    [Fact]
    public void An_empty_record_before_the_end_fails_the_read()
    {
        GitReadException ex = Assert.Throws<GitReadException>(() => IndexEntries.Parse($"100644 {Oid} 0\ta\0\0100644 {Oid} 0\tb\0", Command));

        Assert.Equal(Command + ": answered an empty entry before the end", ex.Message);
    }

    [Theory]
    [InlineData("100644 0123456789abcdef0123456789abcdef01234567 0 a")]
    [InlineData("100600 0123456789abcdef0123456789abcdef01234567 0\ta")]
    [InlineData("040000 0123456789abcdef0123456789abcdef01234567 0\ta")]
    [InlineData("100644 0123456789abcdef0123456789abcdef0123456 0\ta")]
    [InlineData("100644 0123456789abcdef0123456789abcdef0123456g 0\ta")]
    [InlineData("100644 0123456789abcdef0123456789abcdef01234567 10\ta")]
    [InlineData("100644 0123456789abcdef0123456789abcdef01234567 x\ta")]
    [InlineData("100644 0123456789abcdef0123456789abcdef01234567\ta")]
    [InlineData("100644 0123456789abcdef0123456789abcdef01234567 0 extra\ta")]
    [InlineData("100644 0123456789abcdef0123456789abcdef01234567 0\t")]
    public void A_record_git_never_writes_fails_the_read_instead_of_being_skipped(string record)
    {
        GitReadException ex = Assert.Throws<GitReadException>(() => IndexEntries.Parse(record + "\0", Command));

        Assert.StartsWith(Command + ": answered an entry that does not parse: ", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_utf8_blob_is_text_and_carries_no_bytes()
    {
        ScannedBlob blob = ScannedBlob.Of("a.txt", Encoding.UTF8.GetBytes("line é\n"));

        Assert.Equal("line é\n", blob.Text);
        Assert.Empty(blob.Bytes);
        Assert.Equal("a.txt", blob.Path);
    }

    [Fact]
    public void One_leading_byte_order_mark_goes_and_a_second_one_stays()
    {
        Assert.Equal("x", ScannedBlob.Of("a", [0xEF, 0xBB, 0xBF, .. "x"u8]).Text);
        Assert.Equal("\uFEFFx", ScannedBlob.Of("a", [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. "x"u8]).Text);
    }

    [Fact]
    public void A_nul_byte_in_the_first_8000_bytes_makes_the_blob_binary_with_its_raw_bytes()
    {
        byte[] bytes = [.. Enumerable.Repeat((byte)'a', 7999), 0x00, .. "tail"u8];

        ScannedBlob blob = ScannedBlob.Of("a.bin", bytes);

        Assert.Null(blob.Text);
        Assert.Equal(bytes, blob.Bytes);
    }

    [Fact]
    public void A_nul_byte_after_the_first_8000_bytes_leaves_a_valid_utf8_blob_text()
    {
        byte[] bytes = [.. Enumerable.Repeat((byte)'a', 8000), 0x00];

        ScannedBlob blob = ScannedBlob.Of("a.txt", bytes);

        Assert.NotNull(blob.Text);
        Assert.Equal(8001, blob.Text.Length);
    }

    [Fact]
    public void A_blob_with_no_nul_that_is_not_utf8_is_text_for_the_shapes_with_its_columns_kept()
    {
        // M2 of the review of #1300/#1305: a Windows-1252 file (one e-acute byte, 0xE9) is no binary (R-012: binary is a NUL
        // in the first 8000 bytes), so the shape rules read it as text - decoded totally, one character per byte, the ASCII
        // shapes at their byte offsets.
        string token = SyntheticShapes.Token("AKIA", 'Q', 16);
        byte[] bytes = [.. "caf"u8, 0xE9, (byte)' ', .. Encoding.ASCII.GetBytes(token), (byte)'\n'];

        ScannedBlob blob = ScannedBlob.Of("legacy.ini", bytes);

        Assert.NotNull(blob.Text);
        Assert.Equal(bytes.Length, blob.Text.Length);
        Assert.Equal(5, blob.Text.IndexOf(token, StringComparison.Ordinal));
        Assert.StartsWith("caf", blob.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_blob_with_a_nul_and_invalid_utf8_stays_binary()
    {
        byte[] bytes = [.. "zzq"u8, 0xFF, 0x00, .. "vendor"u8];

        ScannedBlob blob = ScannedBlob.Of("blob.bin", bytes);

        Assert.Null(blob.Text);
        Assert.Equal(bytes, blob.Bytes);
    }

    [Fact]
    public void An_empty_blob_is_an_empty_text()
        => Assert.Equal(string.Empty, ScannedBlob.Of("empty.txt", []).Text);
}
