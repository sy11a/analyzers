using System.Globalization;
using Sy11a.Opsec.Inputs;

namespace Sy11a.Opsec.Tests;

/// <summary>
/// The reader of the protected list in process (case 0013 R-010, R-011): the variable names an absolute path outside the
/// scanned work tree, the file is UTF-8, each line trimmed, empty lines and <c>#</c> comments skipped, every other line one
/// fragment with its line number. Every refusal is SYO-LIST with a reason that names neither a fragment nor the path. The
/// variable is process wide, so the rows share the process-state collection; the scope puts it back. The small tier may not
/// set a variable, and the reader has no other seam, so the parser rows live here.
/// </summary>
[Collection(ProcessStateGroup.Name)]
public sealed class ProtectedListLoadTests : IDisposable
{
    private readonly ProcessStateScope _state = new(OpsecTool.ListVariable);

    private readonly string _repository = Directory.CreateTempSubdirectory("sy11a-opsec-root-").FullName;

    private readonly string _side = Directory.CreateTempSubdirectory("sy11a-opsec-side-").FullName;

    public void Dispose()
    {
        _state.Dispose();
        Directory.Delete(_repository, recursive: true);
        Directory.Delete(_side, recursive: true);
    }

    private static async Task<ProtectedListLoad.Outcome> LoadAsync(string? variable, string repository)
    {
        Environment.SetEnvironmentVariable(OpsecTool.ListVariable, variable);
        ProtectedListLoad.Outcome outcome = await ProtectedListLoad.LoadAsync(repository, TestContext.Current.CancellationToken);

        // The outcome carries the fragments or the problem, never both and never neither.
        Assert.True((outcome.Fragments is null) != (outcome.Problem is null), "an outcome carries exactly one of the fragments and the problem");
        return outcome;
    }

    private async Task<ProtectedListLoad.Outcome> LoadTextAsync(string text)
    {
        string list = Path.Combine(_side, "list.txt");
        await File.WriteAllTextAsync(list, text, TestContext.Current.CancellationToken);
        return await LoadAsync(list, _repository);
    }

    private static string Refusal(ProtectedListLoad.Outcome outcome)
    {
        Assert.Null(outcome.Fragments);
        Assert.NotNull(outcome.Problem);
        Assert.Equal("SYO-LIST", outcome.Problem.Id);
        return outcome.Problem.Message;
    }

    [Fact]
    public async Task Lines_are_trimmed_and_empty_lines_and_comments_are_skipped_keeping_the_line_numbersAsync()
    {
        ProtectedListLoad.Outcome outcome = await LoadTextAsync("# the list of the fixture\n\n  zzqvendor  \n\t\n#zzqcomment\n   # zzqindented\nZZQ Project\r\n\tzzqcafé\t");

        Assert.Null(outcome.Problem);
        Assert.Equal(
            [("zzqvendor", 3), ("ZZQ Project", 7), ("zzqcafé", 8)],
            outcome.Fragments!.Select(static fragment => (fragment.Text, fragment.Line)));
    }

    [Fact]
    public async Task A_fragment_of_exactly_three_characters_is_keptAsync()
    {
        ProtectedListLoad.Outcome outcome = await LoadTextAsync("zzq\n");

        Assert.Equal("zzq", Assert.Single(outcome.Fragments!).Text);
    }

    [Fact]
    public async Task The_variable_itself_is_trimmed_before_it_is_readAsync()
    {
        string list = Path.Combine(_side, "padded.txt");
        await File.WriteAllTextAsync(list, "zzqvendor\n", TestContext.Current.CancellationToken);

        ProtectedListLoad.Outcome outcome = await LoadAsync("  " + list + "\t", _repository);

        Assert.Equal("zzqvendor", Assert.Single(outcome.Fragments!).Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_unset_or_empty_variable_is_refusedAsync(string? variable)
    {
        string message = Refusal(await LoadAsync(variable, _repository));

        Assert.Contains("SY11A_OPSEC_LIST is not set", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("protected.txt")]
    [InlineData("./side/protected.txt")]
    [InlineData("~/protected.txt")]
    public async Task A_relative_path_is_refusedAsync(string variable)
    {
        string message = Refusal(await LoadAsync(variable, _repository));

        Assert.Contains("the list path is relative", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_file_is_refused_without_naming_the_pathAsync()
    {
        string list = Path.Combine(_side, "zzqmissing.txt");

        string message = Refusal(await LoadAsync(list, _repository));

        Assert.Contains("does not exist", message, StringComparison.Ordinal);
        Assert.DoesNotContain(_side, message, StringComparison.Ordinal);
        Assert.DoesNotContain("zzqmissing", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_directory_is_refused_as_no_regular_fileAsync()
    {
        string list = Directory.CreateDirectory(Path.Combine(_side, "zzqdir")).FullName;

        string message = Refusal(await LoadAsync(list, _repository));

        Assert.Equal("the list file is a directory, not a regular file", message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n\n   \n")]
    [InlineData("# only a comment\n#zzqvendor\n")]
    public async Task A_list_without_a_fragment_is_refusedAsync(string text)
    {
        string message = Refusal(await LoadTextAsync(text));

        Assert.Equal("the list file holds no fragment: every line is empty or a comment", message);
    }

    [Theory]
    [InlineData("zzqvendor\nzq\n", 2)]
    [InlineData("zzqvendor\n\n  ab  \nzzqproject\n", 3)]
    [InlineData("x\n", 1)]
    public async Task A_fragment_shorter_than_three_characters_is_refused_naming_its_line_onlyAsync(string text, int line)
    {
        string message = Refusal(await LoadTextAsync(text));

        Assert.Equal("line " + line.ToString(CultureInfo.InvariantCulture) + " of the list holds a fragment shorter than 3 characters", message);
    }

    [Fact]
    public async Task A_list_that_is_not_utf8_is_refusedAsync()
    {
        string list = Path.Combine(_side, "latin1.txt");
        await File.WriteAllBytesAsync(list, [.. "zzqvendor\nzzqcaf"u8, 0xE9, 0x0A], TestContext.Current.CancellationToken);

        string message = Refusal(await LoadAsync(list, _repository));

        Assert.Equal("the list file is not valid UTF-8", message);
    }

    [Fact]
    public async Task A_list_that_starts_with_a_byte_order_mark_keeps_its_first_entryAsync()
    {
        // M3 of the review of #1300/#1305: string.Trim leaves U+FEFF, so an editor's BOM made the first entry "\uFEFFzzqvendor",
        // a fragment that never matches - the entry was off without a word. One leading BOM goes after the decode.
        string list = Path.Combine(_side, "bom.txt");
        await File.WriteAllBytesAsync(list, [0xEF, 0xBB, 0xBF, .. "zzqvendor\nzzqproject\n"u8], TestContext.Current.CancellationToken);

        ProtectedListLoad.Outcome outcome = await LoadAsync(list, _repository);

        Assert.Null(outcome.Problem);
        // Ordinal: a culture-aware comparison ignores the zero-width U+FEFF and would call the BOM-carrying text equal.
        Assert.Equal(["zzqvendor", "zzqproject"], outcome.Fragments!.Select(static fragment => fragment.Text), StringComparer.Ordinal);
        Assert.Equal([1, 2], outcome.Fragments!.Select(static fragment => fragment.Line));
    }

    [Theory]
    // M3: a format character (Unicode category Cf) inside a fragment: a zero-width space, a soft hyphen, a zero-width joiner,
    // a bidi mark, and a BOM that is not the file's first character. The fragment could never be the one the run is meant to
    // match, so the list is refused, naming the line and never the entry.
    [InlineData("zzqvendor\nzzq\u200Bproject\n", 2)]
    [InlineData("zzq\u00ADvendor\n", 1)]
    [InlineData("zzqvendor\n\nzzq\u200Dproject\n", 3)]
    [InlineData("zzqvendor\n\u200Ezzqproject\n", 2)]
    [InlineData("zzqvendor\n\uFEFFzzqproject\n", 2)]
    public async Task A_fragment_holding_a_format_character_is_refused_without_naming_itAsync(string text, int line)
    {
        string message = Refusal(await LoadTextAsync(text));

        Assert.Contains("line " + line.ToString(CultureInfo.InvariantCulture), message, StringComparison.Ordinal);
        NoEcho.AssertNone(message, "zzq", "vendor", "project", _side);
    }

    // The list and the repository root of one placement row: where the list really is, and the spellings the run sees.
    private async Task<(string List, string Root)> PlaceAsync(string placement)
    {
        string inside = Path.Combine(_repository, "private", "list.txt");
        string outside = Path.Combine(_side, "real.txt");
        _ = Directory.CreateDirectory(Path.GetDirectoryName(inside)!);
        await File.WriteAllTextAsync(inside, "zzqvendor\n", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(outside, "zzqvendor\n", TestContext.Current.CancellationToken);
        string link = Path.Combine(_side, "link");
        switch (placement)
        {
            case "inside":
                {
                    return (inside, _repository);
                }

            case "file link to inside":
                {
                    _ = File.CreateSymbolicLink(link, inside);
                    return (link, _repository);
                }

            case "directory link to inside":
                {
                    _ = Directory.CreateSymbolicLink(link, Path.GetDirectoryName(inside)!);
                    return (Path.Combine(link, "list.txt"), _repository);
                }

            case "root through a link":
                {
                    _ = Directory.CreateSymbolicLink(link, _repository);
                    return (inside, link);
                }

            case "file link to outside":
                {
                    _ = File.CreateSymbolicLink(link, outside);
                    return (link, _repository);
                }

            default:
                {
                    throw new ArgumentOutOfRangeException(nameof(placement), placement, "no such placement");
                }
        }
    }

    [Theory]
    [InlineData("inside")]
    [InlineData("file link to inside")]
    [InlineData("directory link to inside")]
    [InlineData("root through a link")]
    public async Task A_list_that_resolves_inside_the_work_tree_is_refusedAsync(string placement)
    {
        (string list, string root) = await PlaceAsync(placement);

        string message = Refusal(await LoadAsync(list, root));

        Assert.Equal("the list file resolves inside the scanned repository's work tree: the list is never repository content", message);
    }

    [Fact]
    public async Task A_link_outside_the_work_tree_to_a_list_outside_it_is_readAsync()
    {
        (string list, string root) = await PlaceAsync("file link to outside");

        ProtectedListLoad.Outcome outcome = await LoadAsync(list, root);

        Assert.Equal("zzqvendor", Assert.Single(outcome.Fragments!).Text);
    }

    [Fact]
    public async Task No_refusal_names_a_fragment_or_the_list_pathAsync()
    {
        string[] texts = ["zzqvendor\nzq\n", "#zzqvendor\n", "zzqvendor\n\u00A0z\u00A0\n"];
        foreach (string text in texts)
        {
            ProtectedListLoad.Outcome outcome = await LoadTextAsync(text);
            string message = outcome.Problem?.Message ?? string.Empty;

            Assert.DoesNotContain("zzq", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(_side, message, StringComparison.Ordinal);
        }
    }

    // The masking read of a run that never scans (M4 of the review of #1300/#1305): the same variable and file, no refusal -
    // a list it cannot deliver is null, and one bad line does not silence the lines around it (n2 of the review of #1307).
    private static async Task<IReadOnlyList<ProtectedFragment>?> LoadForMaskingAsync(string? variable)
    {
        Environment.SetEnvironmentVariable(OpsecTool.ListVariable, variable);
        IReadOnlyList<ProtectedFragment>? fragments = await ProtectedListLoad.LoadForMaskingAsync(TestContext.Current.CancellationToken);

        // The masking read answers a list that masks something, or none: never an empty one.
        Assert.True(fragments is null || fragments.Count > 0, "the masking read answered an empty list");
        return fragments;
    }

    [Fact]
    public async Task The_masking_read_keeps_every_line_that_parses_around_a_bad_one_and_drops_a_leading_byte_order_markAsync()
    {
        string list = Path.Combine(_side, "mixed.txt");
        await File.WriteAllBytesAsync(list, [0xEF, 0xBB, 0xBF, .. "zzqvendor\nzq\n# zzqcomment\nzzq\u200Bhidden\n  zzqproject  \n"u8], TestContext.Current.CancellationToken);

        IReadOnlyList<ProtectedFragment>? fragments = await LoadForMaskingAsync(" " + list + " ");

        Assert.NotNull(fragments);
        Assert.Equal([("zzqvendor", 1), ("zzqproject", 5)], fragments.Select(static fragment => (fragment.Text, fragment.Line)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("relative/list.txt")]
    public async Task The_masking_read_of_an_unset_or_relative_variable_is_no_listAsync(string? variable)
        => Assert.Null(await LoadForMaskingAsync(variable));

    [Fact]
    public async Task The_masking_read_of_a_list_that_is_not_utf8_is_no_listAsync()
    {
        string list = Path.Combine(_side, "latin1.txt");
        await File.WriteAllBytesAsync(list, [.. "zzqvendor\nzzqcaf"u8, 0xE9, 0x0A], TestContext.Current.CancellationToken);

        Assert.Null(await LoadForMaskingAsync(list));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("directory")]
    public async Task The_masking_read_of_a_list_it_cannot_open_is_no_list_and_never_throwsAsync(string shape)
    {
        string list = shape is "directory"
            ? Directory.CreateDirectory(Path.Combine(_side, "zzqdir")).FullName
            : Path.Combine(_side, "zzqmissing.txt");

        Assert.Null(await LoadForMaskingAsync(list));
    }

    [Theory]
    [InlineData("")]
    [InlineData("# only a comment\n\n")]
    [InlineData("zq\nab\n")]
    public async Task The_masking_read_of_a_list_without_one_good_fragment_is_no_listAsync(string text)
    {
        string list = Path.Combine(_side, "empty.txt");
        await File.WriteAllTextAsync(list, text, TestContext.Current.CancellationToken);

        Assert.Null(await LoadForMaskingAsync(list));
    }
}
