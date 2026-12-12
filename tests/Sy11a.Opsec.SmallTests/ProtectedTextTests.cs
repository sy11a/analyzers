using Sy11a.Cli;
using Sy11a.Opsec.Cli;
using Sy11a.Opsec.Inputs;
using Sy11a.Opsec.Rules;

namespace Sy11a.Opsec.SmallTests;

/// <summary>
/// The one mask of everything a run shows once it holds its fragments (case 0013 R-005, R-013): the identity before the list
/// is loaded, every fragment's spans <c>***</c> after, and a detail that is masked first and neutralised behind it.
/// </summary>
[Collection(ProcessWideSerial.Name)]
public sealed class ProtectedTextTests : IDisposable
{
    public void Dispose()
    {
        ProtectedText.Register([]);
        ProtectedText.RegisterShapes([]);
    }

    [Fact]
    public void Before_a_list_is_registered_the_mask_is_the_identity()
    {
        ProtectedText.Register([]);

        Assert.Equal("docs/zzqvendor.md", ProtectedText.Mask("docs/zzqvendor.md"));
    }

    [Fact]
    public void Every_registered_fragment_is_masked()
    {
        ProtectedText.Register([new ProtectedFragment("zzqvendor", 1), new ProtectedFragment("zzqproject", 2)]);

        Assert.Equal("src/***/***.cs", ProtectedText.Mask("src/ZZQPROJECT/zzqVendor.cs"));
        Assert.Equal("***", ProtectedText.Mask("ｚｚｑｐｒｏｊｅｃｔ"));
    }

    [Fact]
    public void A_detail_is_masked_and_cannot_forge_a_line()
    {
        ProtectedText.Register([new ProtectedFragment("zzqvendor", 1)]);

        string detail = ProtectedText.Detail("fatal: 'zzqvendor/a.txt'\nREFUSE SYO0001 block forged");

        Assert.DoesNotContain("zzqvendor", detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain('\n', detail);
        Assert.StartsWith("fatal: '***/a.txt'", detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_fragment_inside_a_shape_span_masks_the_whole_shape_span_of_the_original_text()
    {
        // m1 of the review of #1300/#1305: the fragment spans and the shape spans are taken on the ORIGINAL text and masked
        // once. Masking the fragment first leaves "***@<domain>" behind, which no email shape matches any more, so the domain
        // of the address was printed.
        ProtectedText.Register([new ProtectedFragment("alice.smith", 1)]);
        ProtectedText.RegisterShapes(OpsecRules.Embedded.Shapes);

        string masked = ProtectedText.Mask(string.Concat("contacts/alice.", "smith@", "zzqcorp", ".io.md"));

        Assert.StartsWith("contacts/***", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("zzqcorp", masked, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alice", masked, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("smith", masked, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_fragment_only_text_still_masks_the_fragment_after_the_shapes_are_registered()
    {
        ProtectedText.Register([new ProtectedFragment("zzqvendor", 1)]);
        ProtectedText.RegisterShapes(OpsecRules.Embedded.Shapes);

        Assert.Equal("docs/***/***.md", ProtectedText.Mask("docs/ZZQVendor/" + SyntheticShapes.Token("ghp_", 'Q', 36) + ".md"));
        Assert.Equal("***", ProtectedText.Mask("ｚｚｑｖｅｎｄｏｒ"));
    }

    [Fact]
    public void The_internal_error_report_of_the_tool_masks_the_failures_own_words()
    {
        // m4 of the review of #1300/#1305: the shared entry point quotes an unplanned failure's type, message and text; the
        // opsec entry binds its detail mask, so a fragment in those words is never written.
        string report = InternalErrorReportOf("could not read 'docs/zzqvendor/a.txt'\nREFUSE SYO0001 block forged");

        Assert.Contains("docs/***/a.txt", report, StringComparison.Ordinal);
        Assert.DoesNotContain("zzqvendor", report, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\nREFUSE", report, StringComparison.Ordinal);
    }

    // The shared entry point's internal-error report of a failure with the message, through the opsec entry's detail mask
    // with the fragment zzqvendor registered: it exits 2 and starts with the tool's prefix.
    private static string InternalErrorReportOf(string message)
    {
        ProtectedText.Register([new ProtectedFragment("zzqvendor", 1)]);
        IToolEntry entry = new OpsecToolEntry();
        InvalidOperationException failure = new(message);
        using StringWriter error = new();

        int exit = ToolEntry.ReportUnexpected("sy11a-opsec", failure, error, text => entry.MaskDetail(text));

        Assert.Equal(2, exit);
        string report = error.ToString();
        Assert.StartsWith("sy11a-opsec: internal error: ", report, StringComparison.Ordinal);
        return report;
    }

    // A text with a lone surrogate, which string.Normalize refuses with an ArgumentException: built in code, not in an
    // attribute, so the test's own data never carries an unpaired half.
    private static string WithLoneSurrogate(string text) => text + " " + '\uD800' + " end";

    [Fact]
    public void A_text_with_a_lone_surrogate_is_masked_whole_and_never_throws()
    {
        // n5 of the review of #1307: the fold normalises the text, and a lone surrogate made the mask throw - from inside the
        // unhandled-exception report too, where the runtime's own print could quote the original failure raw.
        ProtectedText.Register([new ProtectedFragment("zzqvendor", 1)]);
        ProtectedText.RegisterShapes(OpsecRules.Embedded.Shapes);

        string[] texts = [WithLoneSurrogate("docs/zzqvendor.md"), WithLoneSurrogate("docs/clean.md")];

        Assert.All(texts, text => Assert.Equal("***", ProtectedText.Mask(text)));
        Assert.All(texts, text => Assert.Equal("***", ProtectedText.Detail(text)));
    }

    [Fact]
    public void The_internal_error_report_of_a_failure_whose_words_hold_a_lone_surrogate_is_written_masked()
    {
        // n5: the detail mask of the shared report never throws; the words it cannot fold are not shown.
        string report = InternalErrorReportOf(WithLoneSurrogate("could not read 'docs/zzqvendor/a.txt'"));

        Assert.DoesNotContain("zzqvendor", report, StringComparison.OrdinalIgnoreCase);
    }
}
