using System.Text;

namespace Sy11a.Lint.Report;

// The value MSBuild evaluates for one element (Utilities.GetXmlNodeInnerContents
// in Microsoft.Build): the element's inner TEXT - entity references decoded,
// CDATA sections unwrapped, comments and whitespace-only text nodes dropped,
// child elements' text included - when the content holds no markup but
// comments, or when it starts with a CDATA section; otherwise the RAW inner
// XML (text then CDATA, a child element, a processing instruction). The scan
// is BuildFileMarkerScanner's, the one the index is built from, so the reader
// and the index agree on every comment, CDATA section, processing
// instruction and tag. The value is unknown (null) when the reader cannot
// know it: the element never closes (the file ends, or the close tag of its
// parent comes first), its content opens the same element again, holds a
// broken tag or a DOCTYPE, or holds an entity reference MSBuild cannot
// decode, or the file spells xml:space (MSBuild accepts xml:space="preserve"
// on <Project>, which keeps whitespace-only text nodes) and a whitespace-only
// node would be dropped; the caller takes the strict side then. The value is
// not trimmed: MSBuild keeps the padding of a value (" true " is not
// "true" to a condition; measured). Lines are fed one at a
// time and Feed says when the value is known, so the caller reads no line
// after the one that holds the close tag (or the second open tag).
internal sealed class ElementTextReader : IBuildFileTokenSink
{
    private readonly string _name;
    private readonly bool _whitespaceMayBeKept;
    private readonly BuildFileMarkerScanner _scanner;
    private readonly StringBuilder _innerText = new();
    private readonly StringBuilder _textNode = new();
    private readonly StringBuilder _raw = new();
    private string _line = string.Empty;
    private int _rawLineOffset;
    private bool _fed;
    private Phase _phase;
    private Node _first;
    private bool _hasMarkup;
    private bool _inChildTag;
    private int _depth;

    // `whitespaceMayBeKept`: the file may preserve whitespace-only text
    // nodes (BuildFileIndex.MentionsXmlSpace).
    public ElementTextReader(string name, bool whitespaceMayBeKept)
    {
        _name = name;
        _whitespaceMayBeKept = whitespaceMayBeKept;
        _scanner = new BuildFileMarkerScanner(this);
    }

    private enum Phase
    {
        OpenTag,
        Content,
        Ended,
    }

    private enum Node
    {
        None,
        Text,
        Cdata,
        Other,
    }

    // The value as MSBuild evaluates it, padding kept; null while the
    // element has not ended or when its value is unknown.
    public string? Value { get; private set; }

    // Reads one line from `start` (the '<' of the element's open tag on the
    // first line); true once the value is known or unknown for good.
    public bool Feed(string line, int start)
    {
        if (_fed)
        {
            BreakLine(line);
        }

        _fed = true;
        _line = line;
        _scanner.ScanLine(line, start);
        return _phase is Phase.Ended;
    }

    public void OnMarker(ElementMarker marker)
    {
        if (_phase is not Phase.Content)
        {
            return;
        }

        FlushTextNode();
        if (_phase is not Phase.Content)
        {
            return;
        }

        if (marker.IsClose)
        {
            OnClose(marker);
        }
        else
        {
            OnChildOpen(marker);
        }
    }

    public void OnToken(BuildFileToken token, int end)
    {
        if (_phase is Phase.OpenTag)
        {
            OnOpenTagToken(token, end);
        }
        else if (_phase is Phase.Content)
        {
            FlushTextNode();
            OnContentToken(token);
        }
    }

    public void OnChars(string line, int start, int end, bool cdata)
    {
        if (_phase is not Phase.Content)
        {
            return;
        }

        _ = cdata ? _innerText.Append(line, start, end - start) : _textNode.Append(line, start, end - start);
    }

    // The line break between two lines of the content: a character of the
    // text run or of the CDATA section it stands in, nothing inside a
    // comment, a processing instruction or a tag.
    private void BreakLine(string line)
    {
        if (_phase is not Phase.Content)
        {
            return;
        }

        _ = _raw.Append('\n');
        _rawLineOffset = _raw.Length;
        _ = _raw.Append(line);
        if (_scanner.InCdata)
        {
            _ = _innerText.Append('\n');
        }
        else if (_scanner.InText)
        {
            _ = _textNode.Append('\n');
        }
    }

    // The end of the element's own open tag: a self-closing element's value
    // is empty, a broken tag's is unknown.
    private void OnOpenTagToken(BuildFileToken token, int end)
    {
        if (token is BuildFileToken.SelfClosingTagEnd)
        {
            End(value: string.Empty);
        }
        else if (token is BuildFileToken.BrokenTag)
        {
            End(value: null);
        }
        else if (token is BuildFileToken.OpenTagEnd)
        {
            _phase = Phase.Content;
            _rawLineOffset = -end;
            _ = _raw.Append(_line, end, _line.Length - end);
        }
    }

    // Markup inside the content: a CDATA section, a comment or a processing
    // instruction is a node (a comment is no markup to MSBuild), a child's
    // open tag ends, a DOCTYPE or a broken tag leaves the value unknown.
    private void OnContentToken(BuildFileToken token)
    {
        if (_phase is not Phase.Content)
        {
            return;
        }

        if (token is BuildFileToken.DoctypeStart or BuildFileToken.BrokenTag)
        {
            End(value: null);
            return;
        }

        if (token is BuildFileToken.OpenTagEnd or BuildFileToken.SelfClosingTagEnd)
        {
            EndChildTag(opensChild: token is BuildFileToken.OpenTagEnd);
            return;
        }

        Node node = token switch
        {
            BuildFileToken.CdataStart => Node.Cdata,
            BuildFileToken.CommentStart or BuildFileToken.PiStart => Node.Other,
            _ => Node.None,
        };
        if (node is Node.None)
        {
            return;
        }

        See(node, markup: token is not BuildFileToken.CommentStart);
    }

    // A child element opens: the value is raw from here unless a CDATA
    // section came first; the same element opening again leaves the value
    // unknown (reading on to find which close tag is whose would read the
    // rest of a file of unclosed elements for each of them).
    private void OnChildOpen(ElementMarker marker)
    {
        if (string.Equals(marker.Name, _name, StringComparison.OrdinalIgnoreCase))
        {
            End(value: null);
            return;
        }

        See(Node.Other, markup: true);
        _inChildTag = true;
    }

    private void EndChildTag(bool opensChild)
    {
        _inChildTag = false;
        _depth += opensChild ? 1 : 0;
    }

    // A close tag: a child's, the element's own (the value is known), or the
    // parent's (the element never closed: unknown). The close marker of a
    // split self-closing child belongs to its open tag.
    private void OnClose(ElementMarker marker)
    {
        if (_inChildTag)
        {
            return;
        }

        if (_depth > 0)
        {
            _depth--;
            return;
        }

        if (!string.Equals(marker.Name, _name, StringComparison.OrdinalIgnoreCase))
        {
            End(value: null);
            return;
        }

        _raw.Length = _rawLineOffset + marker.Column - 1;
        End(InnerTextCounts() ? _innerText.ToString() : _raw.ToString());
    }

    // MSBuild returns the inner text when the content holds no markup but
    // comments, or when it starts with a CDATA section; the raw inner XML
    // otherwise.
    private bool InnerTextCounts() => !_hasMarkup || _first is Node.Cdata;

    private void See(Node node, bool markup)
    {
        _hasMarkup |= markup;
        _first = _first is Node.None ? node : _first;
    }

    // The text node that ends at the markup: a node of XML whitespace only
    // is no node (the XML reader under MSBuild drops it) unless the file may
    // preserve it (then the value is unknown); the others count with their
    // entity references decoded.
    private void FlushTextNode()
    {
        if (_textNode.Length is 0)
        {
            return;
        }

        string text = _textNode.ToString();
        _ = _textNode.Clear();
        if (IsXmlWhitespace(text))
        {
            DropWhitespaceNode();
            return;
        }

        See(Node.Text, markup: false);
        if (!XmlEntityText.TryDecode(text, out string decoded))
        {
            End(value: null);
            return;
        }

        _ = _innerText.Append(decoded);
    }

    private void DropWhitespaceNode()
    {
        if (!_whitespaceMayBeKept)
        {
            return;
        }

        End(value: null);
    }

    private static bool IsXmlWhitespace(string text)
    {
        foreach (char c in text)
        {
            if (c is not (' ' or '\t' or '\r' or '\n'))
            {
                return false;
            }
        }

        return true;
    }

    private void End(string? value)
    {
        Value = value;
        _phase = Phase.Ended;
    }
}
