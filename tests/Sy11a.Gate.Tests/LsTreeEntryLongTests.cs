using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The long (<c>ls-tree -l</c>) entry the object listing parses (case 0011 R-062): the fixed fields in front of the first tab,
/// the size right-aligned or <c>-</c>, a path that holds a tab, and every shape that is not understood, which the caller turns
/// into a failed listing and never skips.
/// </summary>
public sealed class LsTreeEntryLongTests
{
    private const string Oid = "0123456789abcdef0123456789abcdef01234567";

    private const string Oid256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static LsTreeEntry.LsTreeFields Read(string entry)
    {
        Assert.True(LsTreeEntry.TryReadLong(entry, out LsTreeEntry.LsTreeFields fields), "not understood: " + entry);
        return fields;
    }

    [Fact]
    public void A_blob_entry_with_a_padded_size_gives_all_five_fields()
    {
        LsTreeEntry.LsTreeFields fields = Read($"100644 blob {Oid}       5\tsrc/a.txt");

        Assert.Equal(new LsTreeEntry.LsTreeFields("100644", LsTreeType.Blob, Oid, 5, "src/a.txt"), fields);
    }

    [Fact]
    public void A_size_with_one_space_of_padding_and_a_wide_size_are_read()
    {
        Assert.Equal(7, Read($"100755 blob {Oid} 7\tx").Size);
        Assert.Equal(1234567890123, Read($"100644 blob {Oid} 1234567890123\tx").Size);
    }

    [Fact]
    public void A_submodule_entry_has_no_size()
    {
        LsTreeEntry.LsTreeFields fields = Read($"160000 commit {Oid}       -\tlib");

        Assert.Equal(LsTreeType.Commit, fields.Type);
        Assert.Null(fields.Size);
    }

    [Fact]
    public void A_tree_entry_has_no_size()
    {
        LsTreeEntry.LsTreeFields fields = Read($"040000 tree {Oid}       -\tsrc");

        Assert.Equal(LsTreeType.Tree, fields.Type);
        Assert.Null(fields.Size);
    }

    [Fact]
    public void A_symlink_mode_is_a_mode_like_any_other()
        => Assert.Equal("120000", Read($"120000 blob {Oid}       5\tlink").Mode);

    [Fact]
    public void A_64_digit_object_id_is_read()
        => Assert.Equal(Oid256, Read($"100644 blob {Oid256}       5\ta").Oid);

    [Fact]
    public void A_path_that_holds_a_tab_or_spaces_is_taken_whole_after_the_first_tab()
    {
        Assert.Equal("dir/a\tb.txt", Read($"100644 blob {Oid}       5\tdir/a\tb.txt").Path);
        Assert.Equal("my file  .txt", Read($"100644 blob {Oid}       5\tmy file  .txt").Path);
    }

    [Theory]
    [InlineData("")]
    [InlineData("100644")]
    [InlineData("100644 blob")]
    [InlineData("100644 blob 0123456789abcdef0123456789abcdef01234567")]
    [InlineData(" blob 0123456789abcdef0123456789abcdef01234567       5\ta")]
    public void An_entry_without_its_fixed_fields_is_not_understood(string entry)
        => Assert.False(LsTreeEntry.TryReadLong(entry, out _));

    [Theory]
    [InlineData("10064")]
    [InlineData("1006444")]
    [InlineData("100648")]
    [InlineData("10064x")]
    [InlineData("+00644")]
    public void A_mode_that_is_not_six_octal_digits_is_not_understood(string mode)
        => Assert.False(LsTreeEntry.TryReadLong($"{mode} blob {Oid}       5\ta", out _));

    [Theory]
    [InlineData("0123456789ABCDEF0123456789abcdef01234567")]
    [InlineData("0123456789abcdef0123456789abcdef0123456")]
    [InlineData("0123456789abcdef0123456789abcdef012345678")]
    [InlineData("0123456789abcdef0123456789abcdef0123456g")]
    [InlineData("--output=0123456789abcdef0123456789abcd")]
    public void An_object_id_that_is_not_a_full_lowercase_hex_id_is_not_understood(string oid)
        => Assert.False(LsTreeEntry.TryReadLong($"100644 blob {oid}       5\ta", out _));

    [Theory]
    [InlineData("tag")]
    [InlineData("BLOB")]
    [InlineData("")]
    public void A_type_a_tree_does_not_hold_is_not_understood(string type)
        => Assert.False(LsTreeEntry.TryReadLong($"100644 {type} {Oid}       5\ta", out _));

    [Theory]
    [InlineData("BAD")]
    [InlineData("-5")]
    [InlineData("+5")]
    [InlineData("5.0")]
    [InlineData("0x5")]
    [InlineData("99999999999999999999")]
    [InlineData("")]
    public void A_size_that_is_neither_a_dash_nor_decimal_digits_a_long_holds_is_not_understood(string size)
        => Assert.False(LsTreeEntry.TryReadLong($"100644 blob {Oid} {size}\ta", out _));

    [Fact]
    public void An_entry_without_a_tab_or_with_an_empty_path_is_not_understood()
    {
        Assert.False(LsTreeEntry.TryReadLong($"100644 blob {Oid}       5 a.txt", out _));
        Assert.False(LsTreeEntry.TryReadLong($"100644 blob {Oid}       5\t", out _));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef01234567", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", true)]
    [InlineData("", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456", false)]
    [InlineData("0123456789abcdef0123456789abcdef012345678", false)]
    [InlineData("0123456789ABCDEF0123456789abcdef01234567", false)]
    [InlineData("HEAD", false)]
    public void IsOid_accepts_only_40_or_64_lowercase_hex_digits(string text, bool expected)
        => Assert.Equal(expected, LsTreeEntry.IsOid(text));
}
