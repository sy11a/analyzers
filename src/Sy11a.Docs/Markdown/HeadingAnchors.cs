using System.Globalization;
using System.Text;

namespace Sy11a.Docs.Markdown;

// The anchors of a document: the slugs of its headings and the values of
// the `id` and `name` attributes of its `<a>` tags.
//
// The slug of a heading is the way GitHub names it: the text of the
// heading, lower-cased, without the characters that are no letters and no
// marks, and with a space as a '-'. A heading that repeats the text of an
// earlier one gets a number behind its slug, so that every heading of a
// document has an anchor of its own.
internal static class HeadingAnchors
{
    // The slug of a text: the anchor of a heading whose text is the text.
    //
    // The text is lower-cased first, and the walk by rune keeps the
    // letters, the marks, the decimal digits, the letter numbers and the
    // connector punctuation, and the '-' and the space. Every other
    // character goes, and every space becomes a '-'.
    //
    // The lower-case of the 'İ' is an 'i' and a dot above it, and the
    // invariant casing leaves the letter as it is, so the walk makes that
    // lower-case itself.
    internal static string Slug(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        StringBuilder slug = new();

        foreach (Rune rune in text.ToLowerInvariant().EnumerateRunes())
        {
            if (rune.Value is ' ' or '-')
            {
                // A space is a '-' of the slug, and a '-' is a '-' of it.
                slug.Append('-');
                continue;
            }

            if (rune.Value == '\u0130')
            {
                // The lower-case of 'İ' is an 'i' and a dot above it, and
                // the invariant casing leaves the letter as it is.
                slug.Append('i');
                slug.Append('\u0307');
                continue;
            }

            if (IsKept(rune))
            {
                AppendRune(slug, rune);
            }
        }

        return slug.ToString();
    }

    // The anchors of a document: the slugs of its headings and the values
    // of the `id` and `name` attributes of its `<a>` tags.
    //
    // A heading whose slug is taken by an earlier heading gets the first
    // number behind its slug that no heading has taken, so that the texts
    // `a`, `a` and `a-1` give the anchors `a`, `a-1` and `a-1-1`. A
    // heading without a slug has no anchor.
    internal static IReadOnlySet<string> Of(MarkdownFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        HashSet<string> anchors = [with(StringComparer.Ordinal)];

        // The number to try next for every slug: the search for a slug
        // starts where the search for the last heading of that slug
        // stopped, so that a text that repeats itself many times costs no
        // more than the number of the headings.
        Dictionary<string, int> next = [with(StringComparer.Ordinal)];

        foreach (MarkdownHeading heading in facts.Headings)
        {
            anchors.Add(Unique(Slug(heading.Text), anchors, next));
        }

        foreach (string anchor in facts.HtmlAnchors)
        {
            anchors.Add(anchor.ToLowerInvariant());
        }

        // A heading without a slug has no anchor.
        _ = anchors.Remove(string.Empty);

        return anchors;
    }

    // The id of a heading: its slug, or the first slug with a number
    // behind it that no heading has taken yet.
    //
    // The search starts at the number the last heading of the same slug
    // stopped at: every number below it was taken then, and the set of
    // the taken anchors only grows.
    private static string Unique(string slug, HashSet<string> taken, Dictionary<string, int> next)
    {
        int number = next.TryGetValue(slug, out int start) ? start : 0;

        string id = Id(slug, number);
        while (taken.Contains(id))
        {
            number++;
            id = Id(slug, number);
        }

        next[slug] = number + 1;
        return id;
    }

    // The id of a heading: its slug, or its slug with a number behind it.
    private static string Id(string slug, int number)
        => number is 0 ? slug : slug + "-" + number.ToString(CultureInfo.InvariantCulture);

    // True when the rune is one of the characters the slug keeps: a
    // letter, a mark, a decimal digit, a letter number or a connector
    // punctuation.
    private static bool IsKept(Rune rune)
    {
        UnicodeCategory category = Rune.GetUnicodeCategory(rune);

        return category is UnicodeCategory.UppercaseLetter
            or UnicodeCategory.LowercaseLetter
            or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter
            or UnicodeCategory.OtherLetter
            or UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark
            or UnicodeCategory.DecimalDigitNumber
            or UnicodeCategory.LetterNumber
            or UnicodeCategory.ConnectorPunctuation;
    }

    // The rune as a text: a rune of the plane of the basic multilingual
    // plane is one character, and the others are a surrogate pair.
    private static void AppendRune(StringBuilder slug, Rune rune)
    {
        if (rune.IsBmp)
        {
            slug.Append((char)rune.Value);
            return;
        }

        slug.Append(rune);
    }
}
