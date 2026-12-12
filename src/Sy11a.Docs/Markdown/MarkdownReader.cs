using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Sy11a.Docs.Markdown;

internal static partial class MarkdownReader
{
    private static readonly MarkdownPipeline _pipeline =
        new MarkdownPipelineBuilder().UsePreciseSourceLocation().Build();

    // An `@` import: the `@` starts the text or follows whitespace, and the
    // path runs to the next whitespace, with `\ ` an escaped space in it. The
    // group is named (MA0023) and the pattern carries a timeout (MA0009).
    [GeneratedRegex(@"(?<!\S)@(?<path>(?:[^\s\\]|\\ )+)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ImportPattern { get; }

    // An `id` or a `name` attribute of a tag: the attribute holds its
    // value between quotes, and the name of the attribute starts behind a
    // character that is no word and no hyphen, so `data-id` and
    // `aria-name` hold no anchor. The pattern reads the attributes of
    // one tag, and the tag itself is found by a linear scan. The group
    // is named (MA0023) and the pattern carries a timeout (MA0009).
    [GeneratedRegex(@"(?<![\w-])(id|name)\s*=\s*[""'](?<value>[^""']*)[""']", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex AnchorAttributePattern { get; }

    public static MarkdownFacts Read(SplitDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        (MarkdownDocument parsed, LineIndex lines) = Parse(document);

        return new MarkdownFacts(
            ReadImports(document, parsed, lines),
            ReadLinks(document, parsed),
            ReadHeadings(document, parsed, lines),
            ReadCodeSpans(document, parsed),
            ReadHtmlAnchors(parsed));
    }

    // The `@` imports of the document only, for the callers that need no
    // other fact (the import closure reads every file it reaches).
    public static IReadOnlyList<MarkdownImport> ReadImports(SplitDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        (MarkdownDocument parsed, LineIndex lines) = Parse(document);

        return ReadImports(document, parsed, lines);
    }

    // The body of the document parsed with the plain CommonMark pipeline,
    // and the line index of the body.
    private static (MarkdownDocument Parsed, LineIndex Lines) Parse(SplitDocument document)
    {
        MarkdownDocument parsed = Markdig.Markdown.Parse(document.Body, _pipeline);
        LineIndex lines = new(document.Body);

        return (parsed, lines);
    }

    // The `@` imports of the document, in the order of the document.
    private static List<MarkdownImport> ReadImports(SplitDocument document, MarkdownDocument parsed, LineIndex lines)
    {
        List<MarkdownImport> imports = [];

        foreach (MarkdownObject node in parsed.Descendants())
        {
            switch (node)
            {
                case HeadingBlock heading:
                    {
                        CollectImports(document, lines, heading, imports);
                        break;
                    }

                case ParagraphBlock paragraph:
                    {
                        CollectImports(document, lines, paragraph, imports);
                        break;
                    }
            }
        }

        return imports;
    }

    // The links of the document, in the order of the document.
    private static List<MarkdownLink> ReadLinks(SplitDocument document, MarkdownDocument parsed)
    {
        List<MarkdownLink> links = [];

        foreach (MarkdownObject node in parsed.Descendants())
        {
            switch (node)
            {
                case LinkInline link:
                    {
                        links.Add(new MarkdownLink(
                            link.Url ?? string.Empty,
                            GetLinkKind(link),
                            link.IsImage,
                            document.BodyStartLine + link.Line,
                            link.Column + 1,
                            LinkText(link)));
                        break;
                    }

                case AutolinkInline autolink:
                    {
                        links.Add(new MarkdownLink(
                            AutolinkUrl(autolink),
                            MarkdownLinkKind.Autolink,
                            IsImage: false,
                            document.BodyStartLine + autolink.Line,
                            autolink.Column + 1,
                            autolink.Url ?? string.Empty));
                        break;
                    }
            }
        }

        return links;
    }

    // The URL of an autolink: the address of an email autolink is no
    // path of the repository, and the scheme of a mail holds it: the
    // URL of the link is the address with the scheme in front of it, so
    // that the rule skips the link as a link of the network.
    //
    // The scheme is written once: an autolink that holds it already
    // keeps its URL as it is.
    private static string AutolinkUrl(AutolinkInline autolink)
    {
        string url = autolink.Url ?? string.Empty;

        if (autolink.IsEmail && !url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            url = "mailto:" + url;
        }

        return url;
    }

    // The plain text of a link: the text of its label, without the markup
    // of the label.
    private static string LinkText(LinkInline link)
    {
        StringBuilder text = new();
        AppendPlainText(link.FirstChild, text);
        return text.ToString();
    }

    // The headings of the document, in the order of the document.
    private static List<MarkdownHeading> ReadHeadings(SplitDocument document, MarkdownDocument parsed, LineIndex lines)
    {
        return [.. parsed.Descendants<HeadingBlock>()
            .Select(heading => new MarkdownHeading(
                heading.Level,
                GetHeadingText(heading),
                GetHeadingLine(document, lines, heading))),];
    }

    // The line of a heading: the line of its text. Markdig reports the line
    // of the underline of a setext heading, so the line comes from the offset
    // of the heading, which is the offset of the text of a setext heading.
    private static int GetHeadingLine(SplitDocument document, LineIndex lines, HeadingBlock heading)
    {
        (int line, _) = lines.PositionOf(heading.Span.Start);
        return document.BodyStartLine + line;
    }

    // The code spans of the document, in the order of the document.
    private static List<MarkdownCodeSpan> ReadCodeSpans(SplitDocument document, MarkdownDocument parsed)
    {
        return [.. parsed.Descendants<CodeInline>()
            .Select(code => new MarkdownCodeSpan(
                code.Content,
                document.BodyStartLine + code.Line,
                code.Column + 1)),];
    }

    // The values of the `id` and `name` attributes of the `<a>` tags of the
    // document, in the order of the document. The tags of an HTML block and
    // the tags of an HTML inline are the tags of the document.
    //
    // A comment holds no anchor: GitHub mints none for the tags of a
    // comment, and the tags of a comment are no tags of the document.
    private static List<string> ReadHtmlAnchors(MarkdownDocument parsed)
    {
        List<string> anchors = [];

        foreach (MarkdownObject node in parsed.Descendants())
        {
            switch (node)
            {
                case HtmlBlock block:
                    {
                        if (block.Type is not HtmlBlockType.Comment)
                        {
                            AddAnchors(block.Lines.ToString(), anchors);
                        }

                        break;
                    }

                case HtmlInline inline:
                    {
                        string tag = inline.Tag ?? string.Empty;
                        if (!tag.StartsWith("<!--", StringComparison.Ordinal))
                        {
                            AddAnchors(tag, anchors);
                        }

                        break;
                    }
            }
        }

        return anchors;
    }

    // The values of the `id` and `name` attributes of the `<a>` tags of a
    // text, in the order of the tags.
    //
    // The tags are found by a linear scan: the scan looks for the `<a` of
    // a tag and for the `>` that ends it, and the attributes are read in
    // the slice of the tag alone. A pattern over the whole text is
    // quadratic when many `<a` starts hold no `>`.
    //
    // A comment holds no tag: the scan jumps over a comment, from its
    // `<!--` to the `-->` that ends it, so a comment that sits inside
    // another tag of the text holds no anchor either. A comment that is
    // not closed holds no tag after it.
    private static void AddAnchors(string text, List<string> anchors)
    {
        int at = 0;

        while (true)
        {
            int start = NextMarkup(text, at);
            if (start < 0)
            {
                return;
            }

            if (text.AsSpan(start).StartsWith("<!--", StringComparison.Ordinal))
            {
                // The comment holds no tag of the document: the scan goes
                // on behind the `-->` that ends it. The search starts
                // inside the `<!--`, for `<!-->` and `<!--->` are whole
                // comments that end where they start (CommonMark 0.31).
                int closed = text.IndexOf("-->", start + 2, StringComparison.Ordinal);
                if (closed < 0)
                {
                    // The comment is not closed in the text: no tag
                    // follows it.
                    return;
                }

                at = closed + 3;
                continue;
            }

            int end = text.IndexOf('>', start, StringComparison.Ordinal);
            if (end < 0)
            {
                // The tag is not closed in the text: no tag follows it.
                return;
            }

            AddTagAnchors(text, start, end, anchors);

            at = end + 1;
        }
    }

    // The values of the `id` and `name` attributes of one tag: they are
    // read in the slice of the tag alone, from the start of the tag to
    // the `>` that ends it.
    private static void AddTagAnchors(string text, int start, int end, List<string> anchors)
    {
        int from = start;

        while (from < end)
        {
            Match match = AnchorAttributePattern.Match(text, from, end - from);
            if (!match.Success)
            {
                return;
            }

            anchors.Add(match.Groups["value"].Value);
            from = match.Index + match.Length;
        }
    }

    // The start of the next markup of a text: the `<a` of a tag or the
    // `<!--` of a comment, and -1 when the text holds no more of them.
    // The scan looks for the '<' of the markup and reads the name behind
    // it, so it moves forward only. The name of a tag is no case, so the
    // scan holds no case either.
    private static int NextMarkup(string text, int from)
    {
        int at = from;

        while (at < text.Length)
        {
            int found = text.IndexOf('<', at, StringComparison.Ordinal);
            if (found < 0)
            {
                return -1;
            }

            int name = found + 1;
            if (name >= text.Length)
            {
                return -1;
            }

            if (text.AsSpan(found).StartsWith("<!--", StringComparison.Ordinal))
            {
                return found;
            }

            if ((text[name] is 'a' or 'A') && name + 1 < text.Length && char.IsWhiteSpace(text[name + 1]))
            {
                return found;
            }

            at = name;
        }

        return -1;
    }

    // Collects the `@` imports of a paragraph or a heading. The code spans,
    // the HTML and the autolinks are blanked out first: an `@` in them is
    // not an import.
    private static void CollectImports(SplitDocument document, LineIndex lines, LeafBlock block, List<MarkdownImport> imports)
    {
        Inline? inline = block.Inline;
        if (inline is null)
        {
            return;
        }

        int start = block.Span.Start;
        StringBuilder text = new(document.Body.Substring(start, block.Span.Length));

        foreach (MarkdownObject node in inline.Descendants())
        {
            switch (node)
            {
                case CodeInline:
                case HtmlInline:
                case AutolinkInline:
                    {
                        Mask(text, node.Span.Start - start, node.Span.Length);
                        break;
                    }
            }
        }

        foreach (Match match in ImportPattern.Matches(text.ToString()))
        {
            string path = match.Groups["path"].Value.Replace("\\ ", " ", StringComparison.Ordinal);
            (int line, int column) = lines.PositionOf(start + match.Index);
            imports.Add(new MarkdownImport(path, document.BodyStartLine + line, column));
        }
    }

    // Blanks out a span of the text. The line breaks stay, so the positions
    // of the text around the span stay right.
    private static void Mask(StringBuilder text, int start, int length)
    {
        if (start < 0 || length <= 0)
        {
            return;
        }

        int end = Math.Min(start + length, text.Length);

        for (int i = start; i < end; i++)
        {
            char c = text[i];
            if (c is not ('\r' or '\n'))
            {
                text[i] = ' ';
            }
        }
    }

    private static MarkdownLinkKind GetLinkKind(LinkInline link)
    {
        if (link.IsAutoLink)
        {
            return MarkdownLinkKind.Autolink;
        }

        if (link.Reference is not null || link.IsShortcut)
        {
            return MarkdownLinkKind.Reference;
        }

        return MarkdownLinkKind.Inline;
    }

    private static string GetHeadingText(HeadingBlock heading)
    {
        StringBuilder text = new();
        AppendPlainText(heading.Inline, text);
        return text.ToString();
    }

    private static void AppendPlainText(Inline? inline, StringBuilder text)
    {
        while (inline is not null)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    {
                        text.Append(literal.Content.ToString());
                        break;
                    }

                case CodeInline code:
                    {
                        text.Append(code.Content);
                        break;
                    }

                case HtmlEntityInline entity:
                    {
                        // The entity is transcoded to a text, and the text
                        // of the entity is the text of the document.
                        text.Append(entity.Transcoded.ToString());
                        break;
                    }

                case AutolinkInline autolink:
                    {
                        text.Append(autolink.Url ?? string.Empty);
                        break;
                    }

                case LinkInline { IsImage: true }:
                    {
                        // The text of an image is its alt text, and the alt
                        // text is no text of the document.
                        break;
                    }

                case ContainerInline container:
                    {
                        AppendPlainText(container.FirstChild, text);
                        break;
                    }
            }

            inline = inline.NextSibling;
        }
    }
}
