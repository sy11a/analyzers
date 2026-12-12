using System.Xml;

namespace Sy11a.Deps.Inputs;

// The one way untrusted XML is opened (case 0011 R-001): every reader of
// project, props and solution text goes through here, so the hardening
// lives in one place — no DTD (prohibited in the settings, and the
// `<!DOCTYPE` scan names it before parsing, so the reader's own refusal
// would not read as malformed), no resolver, a million-character cap on
// the text before parsing and on the document while reading, no comments
// or processing instructions, and a depth limit of 64 checked while
// reading, because `XmlReader` walks with a loop, not a stack, and depth
// alone costs a malicious file nothing to build. Every refusal — DTD,
// oversize, overdeep, malformed — is the one `TfmUnreadableException`
// naming the file label and the reason. The caller sees every node
// through `onNode` and never advances the reader itself, so the depth
// check sees every node the caller reads.
internal static class SafeXml
{
    // The cap counts UTF-16 characters (`string.Length`), so the message
    // says characters, not bytes. The `.sln` reader shares it, so every
    // solution text is bounded by the same number, XML or not.
    internal const int MaxTextLength = 1024 * 1024;

    private const int MaxDepth = 64;

    public static void Read(string text, string label, Action<XmlReader> onNode)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxTextLength)
        {
            throw new TfmUnreadableException($"{label}: larger than 1 million characters");
        }

        if (text.Contains("<!DOCTYPE", StringComparison.Ordinal))
        {
            throw new TfmUnreadableException($"{label}: a DTD is not read");
        }

        try
        {
            using XmlReader reader = XmlReader.Create(new StringReader(text), Settings());
            while (reader.Read())
            {
                if (reader.Depth > MaxDepth)
                {
                    throw new TfmUnreadableException($"{label}: nested deeper than 64");
                }

                onNode(reader);
            }
        }
        catch (XmlException ex)
        {
            throw new TfmUnreadableException($"{label}: not well-formed XML: {ex.Message}", ex);
        }
    }

    private static XmlReaderSettings Settings()
    {
        return new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxTextLength,
            MaxCharactersFromEntities = 0,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
    }
}
