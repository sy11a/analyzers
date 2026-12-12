namespace Sy11a.Lint.Report;

// The markup BuildFileMarkerScanner reports to its sink besides the element
// markers and the character data: where a comment, a CDATA section, a
// processing instruction or a DOCTYPE starts and ends, how an open tag ends,
// and a '<' that opens no markup the scanner can follow.
internal enum BuildFileToken
{
    CommentStart,
    CommentEnd,
    CdataStart,
    CdataEnd,
    PiStart,
    PiEnd,
    DoctypeStart,
    DoctypeEnd,
    OpenTagEnd,
    SelfClosingTagEnd,
    BrokenTag,
}
