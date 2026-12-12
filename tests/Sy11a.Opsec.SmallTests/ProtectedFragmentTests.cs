using System.Text;
using Sy11a.Opsec.Inputs;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// One fragment of the protected list (case 0013 R-010, R-012): its text and line, the needle the text matcher compares
/// (NFKC, upper-invariant), and the byte forms of the binary scan.
/// </summary>
public sealed class ProtectedFragmentTests
{
    [Fact]
    public void The_needle_is_the_nfkc_form_upper_invariant()
    {
        ProtectedFragment fragment = new("ｚｚｑ\uFB01x", 7);

        Assert.Equal("ZZQFIX", fragment.Needle);
        Assert.Equal(7, fragment.Line);
        Assert.Equal("ｚｚｑ\uFB01x", fragment.Text);
    }

    [Fact]
    public void An_ascii_fragment_has_its_utf8_bytes_and_one_utf16_needle_per_byte_order()
    {
        ProtectedFragment fragment = new("zzqvendor", 1);

        Assert.Equal("zzqvendor"u8.ToArray(), fragment.Utf8Bytes);
        Assert.Equal(2, fragment.Utf16Needles.Count);
        Assert.Equal(Encoding.Unicode.GetBytes("zzqvendor"), fragment.Utf16Needles[0]);
        Assert.Equal(Encoding.BigEndianUnicode.GetBytes("zzqvendor"), fragment.Utf16Needles[1]);
    }

    [Fact]
    public void A_non_ascii_fragment_adds_its_upper_and_lower_nfkc_spellings_in_both_byte_orders()
    {
        ProtectedFragment fragment = new("Zzqcafé", 1);

        Assert.Equal(6, fragment.Utf16Needles.Count);
        Assert.Contains(fragment.Utf16Needles, needle => needle.AsSpan().SequenceEqual(Encoding.Unicode.GetBytes("ZZQCAFÉ")));
        Assert.Contains(fragment.Utf16Needles, needle => needle.AsSpan().SequenceEqual(Encoding.BigEndianUnicode.GetBytes("ZZQCAFÉ")));
        Assert.Contains(fragment.Utf16Needles, needle => needle.AsSpan().SequenceEqual(Encoding.Unicode.GetBytes("zzqcafé")));
        Assert.Contains(fragment.Utf16Needles, needle => needle.AsSpan().SequenceEqual(Encoding.BigEndianUnicode.GetBytes("zzqcafé")));
    }
}
