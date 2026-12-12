using System.Text;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// What a scan reads of the index (case 0013 R-003, R-004, R-012, R-013): a text line, a path, a binary blob and a UTF-16
/// one on their bytes, gitlinks (content skipped and counted, path scanned), symbolic links whose target text is scanned but
/// never followed on disk, one finding per position, and the header counts.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class CheckContentCliTests
{
    private const string Hit = "zzqvendor";

    private static string Sha(char digit) => new(digit, 40);

    // The bytes of one fixture file, spelled the way the row names: plain UTF-8, UTF-16 with its byte order mark, or a
    // binary blob - the text between two NUL bytes.
    private static byte[] Encode(string encoding, string text)
    {
        return encoding switch
        {
            "utf8" => Encoding.UTF8.GetBytes(text),
            "utf16le" => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)],
            "utf16be" => [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(text)],
            "binary" => [0x00, 0x01, .. Encoding.UTF8.GetBytes(text), 0x00, 0xFF],
            _ => throw new ArgumentOutOfRangeException(nameof(encoding), encoding, "no such fixture encoding"),
        };
    }

    [Theory]
    [InlineData("docs/notes.md", "utf8", "first line\nwe met ZZQVendor today\n", "docs/notes.md", 2, 8, "binary (shapes not scanned): 0")]
    [InlineData("docs/ZZQVendor-notes.md", "utf8", "clean content\n", "docs/***-notes.md", 1, 1, "binary (shapes not scanned): 0")]
    [InlineData("assets/blob.bin", "binary", "x ZZQVENDOR y\nzzqvendor", "assets/blob.bin", 1, 1, "binary (shapes not scanned): 1")]
    [InlineData("notes-le.txt", "utf16le", "first\r\nZZQVendor second\r\n", "notes-le.txt", 1, 1, "binary (shapes not scanned): 1")]
    [InlineData("notes-be.txt", "utf16be", "first\nzzqvendor\n", "notes-be.txt", 1, 1, "binary (shapes not scanned): 1")]
    // A path and line 1 that hold the fragment at the same 1:1 are one leak, shown once.
    [InlineData("d/zzqvendor.txt", "utf8", "zzqvendor first line\n", "d/***.txt", 1, 1, "binary (shapes not scanned): 0")]
    [InlineData("zzqvendor.bin", "binary", "ZZQVENDOR", "***.bin", 1, 1, "binary (shapes not scanned): 1")]
    public async Task A_tracked_hit_is_one_finding_at_its_place_with_the_path_maskedAsync(
        string path, string encoding, string text, string shownPath, int line, int column, string header)
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("# fixture list", Hit);
        fixture.WriteBytes(path, Encode(encoding, text));
        await fixture.CommitAllAsync();

        OpsecResult result = await fixture.CheckAsync(1, "check", "--full");

        Assert.Equal((shownPath, line, column, "protected identifier (list entry 2)"), result.SingleHit());
        result.AssertHeader("scanned: 2 files", header);
        Assert.DoesNotContain("vendor", result.Run.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_clean_binary_blob_is_counted_and_passesAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        fixture.WriteBytes("assets/clean.bin", Encode("binary", "zzq vendor"));
        await fixture.CommitAllAsync();

        OpsecResult result = await fixture.CheckAsync(0, "check", "--full");

        result.AssertClean("binary (shapes not scanned): 1");
    }

    [Fact]
    public async Task A_gitlink_has_no_content_to_scan_and_is_counted_in_the_headerAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        await fixture.GitAsync("update-index", "--add", "--cacheinfo", "160000," + Sha('1') + ",modules/one");
        await fixture.GitAsync("update-index", "--add", "--cacheinfo", "160000," + Sha('2') + ",modules/two");

        OpsecResult result = await fixture.CheckAsync(0, "check", "--full");

        result.AssertClean("gitlinks: 2", "scanned: 1 file");
    }

    [Fact]
    public async Task A_gitlink_whose_path_holds_a_fragment_is_one_finding_at_1_1Async()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        await fixture.GitAsync("update-index", "--add", "--cacheinfo", "160000," + Sha('3') + ",modules/zzqvendor");

        OpsecResult result = await fixture.CheckAsync(1, "check", "--full");

        Assert.Equal(("modules/***", 1, 1, "protected identifier (list entry 1)"), result.SingleHit());
        result.AssertHeader("gitlinks: 1");
        Assert.DoesNotContain("zzqvendor", result.Run.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("current", "releases/zzqvendor-build", "current", 10)]
    [InlineData("zzqvendor-link", "README.md", "***-link", 1)]
    public async Task A_symbolic_link_is_found_by_its_target_text_or_its_own_pathAsync(string link, string target, string shownPath, int column)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixture creates a POSIX symbolic link");
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        _ = File.CreateSymbolicLink(fixture.FullPath(link), target);
        await fixture.CommitAllAsync();

        OpsecResult result = await fixture.CheckAsync(1, "check", "--full");

        Assert.Equal((shownPath, 1, column, "protected identifier (list entry 1)"), result.SingleHit());
        result.AssertHeader("symlinks: 1 (targets scanned)", "scanned: 1 file");
    }

    [Fact]
    public async Task A_symbolic_link_to_a_file_outside_the_repository_is_never_followedAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the fixture creates a POSIX symbolic link");
        using OpsecFixture fixture = await OpsecFixture.CreateAsync(Hit);
        string outside = Path.Combine(fixture.SideDirectory, "outside.txt");
        await File.WriteAllTextAsync(outside, "the zzqvendor secret\n", TestContext.Current.CancellationToken);
        _ = File.CreateSymbolicLink(fixture.FullPath("pointer"), outside);
        await fixture.CommitAllAsync();

        OpsecResult result = await fixture.CheckAsync(0, "check", "--full");

        result.AssertClean("symlinks: 1 (targets scanned)");
    }

    [Fact]
    public async Task Two_fragments_give_their_own_list_entries_and_the_findings_are_orderedAsync()
    {
        using OpsecFixture fixture = await OpsecFixture.CreateAsync("zzqvendor", string.Empty, "# second fragment", "zzqproject");
        await fixture.CommitAsync(("b.txt", "zzqproject\n"), ("a.txt", "x\nzzqvendor and zzqproject\n"));

        OpsecResult result = await fixture.CheckAsync(1, "check", "--full");

        Assert.Equal(
            [
                ("a.txt", 2, 1, "protected identifier (list entry 1)"),
                ("a.txt", 2, 15, "protected identifier (list entry 4)"),
                ("b.txt", 1, 1, "protected identifier (list entry 4)"),
            ],
            result.Sarif.Results.Select(static hit => (hit.Uri, hit.Line, hit.Column, hit.Message)));
        Assert.Equal(
            result.Sarif.Results.Select(static hit => "REFUSE SYO0001 block " + hit.Message),
            result.Run.RefuseLines,
            StringComparer.Ordinal);
    }
}
