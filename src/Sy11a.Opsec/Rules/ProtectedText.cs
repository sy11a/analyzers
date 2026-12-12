using System.Text;
using Sy11a.Gate;
using Sy11a.Opsec.Inputs;

namespace Sy11a.Opsec.Rules;

// The one mask of everything the run shows once it holds its fragments (the security code of
// case 0013): each span a fragment matches becomes `***`, and once the run has loaded its
// rule table each span a shape of the two shape rules matches in the shown text becomes
// `***` too - a path of the index is tracked content the shape rules scan (R-004), so what
// they find in a shown path (`keys/ghp_...`, `people/someone@example.com`) is never printed
// either. Before the list is loaded the mask is the identity: no fragment is known, so none
// can leak; before the rule table is loaded the shape spans are not known either.
//
// The spans are all taken on the ORIGINAL text and masked once (m1 of the review over
// #1300 + #1305): the fragment spans and the shape spans merge - an email whose local part
// holds a fragment is one masked span, not a fragment mask that leaves `***@<domain>`
// behind for a shape that no longer matches it - and a fragment whose fold-match no honest
// mapping can name on the original sends the whole text, the fallback the fragment mask has
// always kept: a text known to hold a fragment is never shown as though it held none.
internal static class ProtectedText
{
    private static IReadOnlyList<ProtectedFragment> _fragments = [];

    private static IReadOnlyList<OpsecShape> _secretShapes = [];

    private static IReadOnlyList<OpsecShape> _engagementShapes = [];

    // The fragments every shown text is masked through. Registered once, when the run read
    // its list: they never change inside a run.
    public static void Register(IReadOnlyList<ProtectedFragment> fragments)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        _fragments = fragments;
    }

    // The shapes of the rule table every shown text is masked through beside the
    // fragments: the secret shapes and the engagement shapes of the shipped file, split
    // by the rule they serve. Registered once, when the run loaded its rule table
    // (CheckCommand): they never change inside a run.
    public static void RegisterShapes(IReadOnlyList<OpsecShape> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        _secretShapes = [.. shapes.Where(static shape => shape.Rule is OpsecRules.SecretRuleId)];
        _engagementShapes = [.. shapes.Where(static shape => shape.Rule is OpsecRules.EngagementRuleId)];
    }

    // The text with every fragment's and every shape's matched spans masked (R-013), all
    // the spans taken on the original text and rewritten once, from the end backwards.
    public static string Mask(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_fragments.Count is 0 && _secretShapes.Count is 0 && _engagementShapes.Count is 0)
        {
            return text;
        }

        List<(int Start, int End)> spans = ShapeSpans(text);

        // The fold every fragment's match is judged on, taken once: the text
        // NFKC-normalised and uppercased invariantly, the same fold the scan compares
        // through (FragmentMatcher). When the fold maps character for character onto the
        // original, a fold-match's index names a span of the original; when it does not,
        // the spans the mapping cannot name keep the whole-text fallback below. A text
        // the normaliser refuses (a lone surrogate, n5 of the review over #1307) is the
        // whole-text fallback too: the mask is total, and a text it cannot judge is
        // never shown as though it held no fragment.
        string normalised;
        try
        {
            normalised = text.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            return "***";
        }

        string folded = normalised.ToUpperInvariant();
        bool maps = string.Equals(normalised, text, StringComparison.Ordinal) && folded.Length == text.Length;
        foreach (ProtectedFragment fragment in _fragments)
        {
            if (CollectFragmentSpans(text, folded, maps, fragment, spans))
            {
                return "***";
            }
        }

        return MaskSpans(text, spans);
    }

    // The text of a detail the run shows outside the report (R-005: the REFUSE lines) or in
    // a problem built from a failure's own words: masked first - a git failure quotes paths -
    // and neutralised behind it, so the untrusted words can neither carry a fragment nor
    // forge a line or an escape.
    public static string Detail(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ShownText.Neutralise(Mask(text));
    }

    // The spans the two shape rules match in the ORIGINAL text: the secret hits of the
    // secret shapes and the classified findings of the engagement shapes, one span each.
    // A shape's pattern names its own span character for character, so no whole-text
    // fallback sits here - the fragment mask needs one (the fold-match no mapping can
    // name), a regex does not. The spans of the two rules can overlap - an email whose
    // local part holds a token shape - and merge with each other and with the fragment
    // spans in the one rewrite (MaskSpans).
    private static List<(int Start, int End)> ShapeSpans(string text)
    {
        if (_secretShapes.Count is 0 && _engagementShapes.Count is 0)
        {
            return [];
        }

        return
        [
            .. ShapeScan.SecretSpans(text, _secretShapes).Select(static span => (Start: span.Index, End: span.Index + span.Length)),
            .. EngagementDataRule.Classified(text, _engagementShapes).Select(static finding => (finding.Start, finding.End)),
        ];
    }

    // The fragment's spans on the original text, added to the shared list: every
    // case-insensitive ordinal occurrence of the fragment's own spelling - locatable by
    // definition - and, when the fold maps character for character, every occurrence of
    // the fragment's needle in the fold, whose index names the same span of the original.
    // Returns true when the fragment matched under the fold and no honest mapping can
    // name where: the whole-text `***` fallback (a text known to hold a fragment is never
    // shown as though it held none), decided exactly as the per-fragment mask decided it
    // - the spelling masked first, and the fold asked whether it still holds the needle.
    private static bool CollectFragmentSpans(string text, string folded, bool maps, ProtectedFragment fragment, List<(int Start, int End)> spans)
    {
        if (fragment.Needle.Length is 0 || !folded.Contains(fragment.Needle, StringComparison.Ordinal))
        {
            return false;
        }

        List<(int Start, int End)> spelled = [];
        AddOccurrences(text, fragment.Text, StringComparison.OrdinalIgnoreCase, spelled);
        spans.AddRange(spelled);
        if (maps)
        {
            AddOccurrences(folded, fragment.Needle, StringComparison.Ordinal, spans);
            return false;
        }

        return FragmentMatcher.TextContains(MaskSpans(text, spelled), fragment);
    }

    // Every occurrence of the needle in the haystack, as the span it names: the one loop
    // both the spelled spans and the fold spans are collected with - the needle may be
    // empty to the caller's eye, so the callers that can hold one guard before they come.
    private static void AddOccurrences(string haystack, string needle, StringComparison comparison, List<(int Start, int End)> spans)
    {
        int at = haystack.IndexOf(needle, comparison);
        while (at >= 0)
        {
            spans.Add((at, at + needle.Length));
            at = haystack.IndexOf(needle, at + 1, comparison);
        }
    }

    // The text with the spans masked: sorted, merged - spans of different fragments and of
    // the shapes overlap, and one merged span masks the whole of what any of them matched -
    // and rewritten from the end backwards, so the earlier spans keep their indices while
    // the later ones are already replaced.
    private static string MaskSpans(string text, List<(int Start, int End)> spans)
    {
        if (spans.Count is 0)
        {
            return text;
        }

        spans.Sort(static (left, right) => left.Start != right.Start ? left.Start.CompareTo(right.Start) : left.End.CompareTo(right.End));
        List<(int Start, int End)> merged = [];
        (int start, int end) = spans[0];
        for (int i = 1; i < spans.Count; i++)
        {
            if (spans[i].Start > end)
            {
                merged.Add((start, end));
                (start, end) = spans[i];
            }
            else if (spans[i].End > end)
            {
                end = spans[i].End;
            }
        }

        merged.Add((start, end));
        for (int i = merged.Count - 1; i >= 0; i--)
        {
            text = text.Remove(merged[i].Start, merged[i].End - merged[i].Start).Insert(merged[i].Start, "***");
        }

        return text;
    }
}
