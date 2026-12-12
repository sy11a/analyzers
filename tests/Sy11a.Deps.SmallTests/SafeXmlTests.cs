using System.Globalization;
using System.Xml;
using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// The one way untrusted XML is opened (0011 R-001, plan ruling "DepsInputs reads XML"): the DTD, the size cap, the depth
/// limit and malformed text are each refused with their own message naming the label, and a refusal is always a
/// <see cref="TfmUnreadableException"/>.
/// </summary>
public sealed class SafeXmlTests
{
    private const string Label = "f.xml";

    private static List<string> Elements(string text)
    {
        List<string> names = [];
        SafeXml.Read(text, Label, reader =>
        {
            if (reader.NodeType is not XmlNodeType.Element)
            {
                return;
            }

            names.Add(reader.LocalName);
        });
        return names;
    }

    private static string Nested(int depth)
        => string.Concat(Enumerable.Repeat("<a>", depth)) + string.Concat(Enumerable.Repeat("</a>", depth));

    private static string Refusal(string text)
        => Assert.Throws<TfmUnreadableException>(() => SafeXml.Read(text, Label, static _ => { })).Message;

    [Fact]
    public void The_caller_sees_every_element_in_document_order() =>
        Assert.Equal(["a", "b", "c"], Elements("<a><b/><c/></a>"));

    [Fact]
    public void Comments_and_processing_instructions_are_not_shown_to_the_caller()
    {
        List<XmlNodeType> kinds = [];
        SafeXml.Read("<?xml version=\"1.0\"?><a><!-- c --><?pi x?><b/></a>", Label, reader => kinds.Add(reader.NodeType));

        Assert.DoesNotContain(XmlNodeType.Comment, kinds);
        Assert.DoesNotContain(XmlNodeType.ProcessingInstruction, kinds);
    }

    [Fact]
    public void A_null_text_is_an_argument_error() =>
        _ = Assert.Throws<ArgumentNullException>(() => SafeXml.Read(null!, Label, static _ => { }));

    // ---- the DTD

    [Fact]
    public void A_document_with_an_entity_declaring_DTD_is_refused_by_name()
    {
        const string text = "<!DOCTYPE a [<!ENTITY x \"y\">]><a>&x;</a>";

        Assert.Equal("f.xml: a DTD is not read", Refusal(text));
    }

    [Fact]
    public void An_empty_DTD_is_refused_too() =>
        Assert.Equal("f.xml: a DTD is not read", Refusal("<!DOCTYPE a><a/>"));

    [Fact]
    public void A_DOCTYPE_inside_a_comment_is_refused_too_because_the_scan_reads_text() =>
        Assert.Equal("f.xml: a DTD is not read", Refusal("<a><!-- <!DOCTYPE --></a>"));

    [Fact]
    public void A_DOCTYPE_in_another_case_is_still_refused_by_the_reader_as_malformed()
    {
        string message = Refusal("<!doctype a><a/>");

        Assert.StartsWith("f.xml: not well-formed XML: ", message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entity_reference_without_a_DTD_is_malformed_and_never_expanded()
    {
        string message = Refusal("<a>&x;</a>");

        Assert.StartsWith("f.xml: not well-formed XML: ", message, StringComparison.Ordinal);
    }

    // ---- the size

    [Fact]
    public void A_text_one_character_over_the_cap_is_refused_by_size()
    {
        string text = new('a', SafeXml.MaxTextLength + 1);

        Assert.Equal("f.xml: larger than 1 million characters", Refusal(text));
    }

    [Fact]
    public void A_text_exactly_at_the_cap_passes_the_size_check_and_fails_as_malformed()
    {
        string text = new('a', SafeXml.MaxTextLength);

        string message = Refusal(text);

        Assert.DoesNotContain("larger than", message, StringComparison.Ordinal);
        Assert.StartsWith("f.xml: not well-formed XML: ", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_large_well_formed_document_under_the_cap_is_read()
    {
        string text = "<a>" + new string('x', 900_000) + "</a>";

        Assert.Equal(["a"], Elements(text));
    }

    [Fact]
    public void The_size_is_checked_before_the_DTD_scan()
    {
        string text = "<!DOCTYPE a>" + new string('a', SafeXml.MaxTextLength);

        Assert.Equal("f.xml: larger than 1 million characters", Refusal(text));
    }

    // ---- the depth

    [Fact]
    public void A_document_65_elements_deep_is_read() =>
        Assert.Equal(65, Elements(Nested(65)).Count);

    [Fact]
    public void A_document_66_elements_deep_is_refused_by_depth() =>
        Assert.Equal("f.xml: nested deeper than 64", Refusal(Nested(66)));

    [Fact]
    public void A_very_deep_document_is_refused_before_the_caller_sees_its_bottom()
    {
        int seen = 0;
        TfmUnreadableException ex = Assert.Throws<TfmUnreadableException>(
            () => SafeXml.Read(Nested(5000), Label, _ => seen++));

        Assert.Equal("f.xml: nested deeper than 64", ex.Message);
        Assert.True(seen <= 70, "the caller saw " + seen.ToString(CultureInfo.InvariantCulture) + " nodes");
    }

    // ---- malformed

    [Fact]
    public void A_mismatched_end_tag_is_malformed_and_keeps_the_readers_exception()
    {
        TfmUnreadableException ex = Assert.Throws<TfmUnreadableException>(
            () => SafeXml.Read("<a><b></a>", Label, static _ => { }));

        Assert.StartsWith("f.xml: not well-formed XML: ", ex.Message, StringComparison.Ordinal);
        _ = Assert.IsType<XmlException>(ex.InnerException);
    }

    [Fact]
    public void An_empty_text_is_malformed() =>
        Assert.StartsWith("f.xml: not well-formed XML: ", Refusal(string.Empty), StringComparison.Ordinal);

    [Fact]
    public void The_label_names_the_file_in_every_refusal()
    {
        TfmUnreadableException ex = Assert.Throws<TfmUnreadableException>(
            () => SafeXml.Read("<!DOCTYPE a><a/>", "src/x/Directory.Build.props", static _ => { }));

        Assert.Equal("src/x/Directory.Build.props: a DTD is not read", ex.Message);
    }
}
