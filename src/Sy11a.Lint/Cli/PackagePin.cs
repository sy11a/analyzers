namespace Sy11a.Lint.Cli;

// R-043 (0005 step 5 T3, MVP): the pure text rewrite behind `sy11a-lint bump`. The
// input is the exact text of a Directory.Packages.props plus the target version; the
// output is the new text with only the Version attribute value of the one
// PackageVersion or GlobalPackageReference element whose Include is Sy11a.Analyzers
// (ordinal-ignore-case) changed, or an error message. No file IO here: the caller
// reads and writes the file, so every other byte stays identical (no XML
// reformatting).
//
// The type lives in Sy11a.Lint.Cli (the LintCli architecture layer), not in a
// Bump namespace: the gate's IDE0130 pins namespaces to folders, and Cli -> Bump ->
// Cli would be a namespace cycle (SYA0003), which no architecture.yaml edit can fix.
internal static class PackagePin
{
    private const string PackageId = "Sy11a.Analyzers";
    private const string PackageVersionElementName = "PackageVersion";
    private const string GlobalPackageReferenceElementName = "GlobalPackageReference";
    private const string IncludeAttributeName = "Include";
    private const string VersionAttributeName = "Version";

    // R-073: a consumer may pin the analyzers as <PackageVersion> or as
    // <GlobalPackageReference> (the policy scanner accepts both), so exactly one
    // matching element in total across both names is rewritten.
    private static readonly string[] _elementNames =
        [PackageVersionElementName, GlobalPackageReferenceElementName];

    // The '<' markup that is not an element, with the terminator that ends it.
    private static readonly (string Open, string Close)[] _nonElementMarkup =
    [
        ("<!--", "-->"),
        ("<![CDATA[", "]]>"),
        ("<?", "?>"),
    ];

    public static Outcome Rewrite(string text, string version)
    {
        int matchCount = 0;
        string? oldVersion = null;
        int valueStart = -1;
        int valueLength = 0;

        int searchFrom = 0;
        while (TryNextTagStart(text, searchFrom, out int tagStart))
        {
            int tagEnd = FindTagEnd(text, tagStart);
            if (tagEnd < 0)
            {
                break;
            }

            searchFrom = tagEnd + 1;

            // The '<' hit must be one of the pinned element names in full, not a longer
            // name that merely starts with one (<PackageVersions) or a closing tag.
            string? elementName = MatchElementName(text, tagStart, tagEnd);
            if (elementName is null)
            {
                continue;
            }

            Attributes attributes = ScanAttributes(text, tagStart + 1 + elementName.Length, tagEnd);
            if (!attributes.IsMatch)
            {
                continue;
            }

            if (attributes.VersionStart < 0)
            {
                return new Outcome.Failed(
                    $"the {elementName} element for {PackageId} has no {VersionAttributeName} attribute");
            }

            matchCount++;
            oldVersion = attributes.Version;
            valueStart = attributes.VersionStart;
            valueLength = attributes.VersionLength;
        }

        return matchCount switch
        {
            0 => new Outcome.Failed(
                $"no {PackageVersionElementName} or {GlobalPackageReferenceElementName} element for {PackageId}"),
            1 => new Outcome.Rewritten(
                string.Concat(text.AsSpan(0, valueStart), version, text.AsSpan(valueStart + valueLength)),
                oldVersion!),
            _ => new Outcome.Failed(
                $"more than one {PackageVersionElementName} or {GlobalPackageReferenceElementName} element for {PackageId}"),
        };
    }

    // The pinned element name that starts right after the '<' at tagStart and ends at
    // a name boundary, or null when neither candidate name is there in full.
    private static string? MatchElementName(string text, int tagStart, int tagEnd)
    {
        foreach (string elementName in _elementNames)
        {
            int nameEnd = tagStart + 1 + elementName.Length;
            if (nameEnd <= text.Length
                && text.AsSpan(tagStart + 1, elementName.Length)
                    .Equals(elementName.AsSpan(), StringComparison.OrdinalIgnoreCase)
                && IsTagNameBoundary(text, nameEnd, tagEnd))
            {
                return elementName;
            }
        }

        return null;
    }

    // The outcome of PackagePin.Rewrite: either the new file text (only the pinned
    // version's bytes changed) plus the version it had before, or a failure message.
    internal abstract record Outcome
    {
        private Outcome() { }

        internal sealed record Rewritten(string Text, string OldVersion) : Outcome;

        internal sealed record Failed(string Message) : Outcome;
    }

    private readonly struct Attributes(string? version, int versionStart, int versionLength)
    {
        public static Attributes NotAMatch { get; } = new(version: null, versionStart: -1, versionLength: 0);

        public bool IsMatch => Version is not null;

        public string? Version { get; } = version;

        public int VersionStart { get; } = versionStart;

        public int VersionLength { get; } = versionLength;
    }

    // True when the character after the scanned element name ends the name (end of
    // tag, whitespace, or a self-closing slash).
    private static bool IsTagNameBoundary(string text, int position, int tagEnd) =>
        position >= tagEnd || char.IsWhiteSpace(text[position]) || text[position] is '/' or '>';

    // The start of the next '<' after searchFrom that opens an element, skipping whole
    // comments, CDATA sections and processing instructions: an apostrophe inside them
    // must not open a quoted "attribute value" for FindTagEnd and hide the pin that
    // follows. False when nothing element-like remains (only unterminated non-element
    // markup is left, or none).
    private static bool TryNextTagStart(string text, int searchFrom, out int tagStart)
    {
        int position = searchFrom;
        while (true)
        {
            int start = text.IndexOf('<', position, StringComparison.Ordinal);
            if (start < 0)
            {
                break;
            }

            if (TrySkipNonElement(text, start, out int next))
            {
                if (next < 0)
                {
                    break;
                }

                position = next;
                continue;
            }

            tagStart = start;
            return true;
        }

        tagStart = -1;
        return false;
    }

    // True when the '<' at tagStart opens markup that is not an element: a comment
    // (<!-- ... -->), a CDATA section (<![CDATA[ ... ]]>) or a processing instruction
    // (<? ... ?>). next is then the index just past the markup's terminator, or -1 when
    // the terminator is missing (treated like an unclosed tag by the caller).
    private static bool TrySkipNonElement(string text, int tagStart, out int next)
    {
        foreach ((string open, string close) in _nonElementMarkup)
        {
            if (StartsWith(text, tagStart, open))
            {
                int end = text.IndexOf(close, tagStart + open.Length, StringComparison.Ordinal);
                next = end < 0 ? -1 : end + close.Length;
                return true;
            }
        }

        next = -1;
        return false;
    }

    // True when the marker appears in full at position (ordinal).
    private static bool StartsWith(string text, int position, string marker) =>
        text.AsSpan(position).StartsWith(marker, StringComparison.Ordinal);

    // Index of the '>' closing the tag that starts at tagStart, honouring quoted
    // attribute values; -1 when the tag is never closed.
    private static int FindTagEnd(string text, int tagStart)
    {
        char quote = '\0';
        for (int i = tagStart; i < text.Length; i++)
        {
            char c = text[i];
            if (quote is '\0')
            {
                if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c is '>')
                {
                    return i;
                }
            }
            else if (c == quote)
            {
                quote = '\0';
            }
        }

        return -1;
    }

    private static Attributes ScanAttributes(string text, int scanStart, int tagEnd)
    {
        int position = scanStart;
        string? include = null;
        string? version = null;
        int versionStart = -1;
        int versionLength = 0;

        while (TryNextAttributeValue(text, tagEnd, ref position, out string? name, out string? value, out int start, out int length))
        {
            if (string.Equals(name, IncludeAttributeName, StringComparison.OrdinalIgnoreCase))
            {
                include = value;
            }
            else if (string.Equals(name, VersionAttributeName, StringComparison.OrdinalIgnoreCase))
            {
                version = value;
                versionStart = start;
                versionLength = length;
            }
        }

        return string.Equals(include, PackageId, StringComparison.OrdinalIgnoreCase)
            ? new Attributes(version, versionStart, versionLength)
            : Attributes.NotAMatch;
    }

    // Reads the next `name="value"` or `name='value'` pair (the closing quote must be
    // the same character as the opening one) from position, skipping over anything
    // else (whitespace, bare attribute names, the self-closing slash). False at the
    // end of the tag text.
    private static bool TryNextAttributeValue(
        string text,
        int tagEnd,
        ref int position,
        out string name,
        out string value,
        out int valueStart,
        out int valueLength)
    {
        name = string.Empty;
        value = string.Empty;
        valueStart = -1;
        valueLength = 0;

        while (position < tagEnd)
        {
            SkipSpaces(text, tagEnd, ref position);
            if (AtTagEnd(text, tagEnd, position))
            {
                return false;
            }

            int nameStart = position;
            ReadName(text, tagEnd, ref position);
            string attributeName = text[nameStart..position];

            SkipSpaces(text, tagEnd, ref position);
            if (AtTagEnd(text, tagEnd, position) || text[position] is not '=')
            {
                continue;
            }

            position++;
            SkipSpaces(text, tagEnd, ref position);
            if (AtTagEnd(text, tagEnd, position))
            {
                continue;
            }

            char quote = text[position];
            if (quote is not ('"' or '\''))
            {
                continue;
            }

            position++;
            valueStart = position;
            while (position < tagEnd && text[position] != quote)
            {
                position++;
            }

            if (AtTagEnd(text, tagEnd, position))
            {
                return false;
            }

            valueLength = position - valueStart;
            value = text.Substring(valueStart, valueLength);
            name = attributeName;
            position++;
            return true;
        }

        return false;
    }

    private static void SkipSpaces(string text, int tagEnd, ref int position)
    {
        while (position < tagEnd && char.IsWhiteSpace(text[position]))
        {
            position++;
        }
    }

    private static void ReadName(string text, int tagEnd, ref int position)
    {
        while (position < tagEnd && !char.IsWhiteSpace(text[position]) && text[position] is not '=' and not '/' and not '>')
        {
            position++;
        }
    }

    private static bool AtTagEnd(string text, int tagEnd, int position) =>
        position >= tagEnd || text[position] is '/' or '>';
}
