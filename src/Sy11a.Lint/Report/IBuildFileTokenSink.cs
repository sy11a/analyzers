namespace Sy11a.Lint.Report;

// What BuildFileMarkerScanner finds, in the order it stands in the file. The
// index builder keeps the element markers only; ElementTextReader reads an
// element's value from all of it, so the two never disagree on where a
// comment, a CDATA section, a processing instruction or a tag starts or ends.
internal interface IBuildFileTokenSink
{
    // An open tag at its '<', a close tag, or the close of a self-closing
    // element whose open tag ran over the line break (at its '/').
    void OnMarker(ElementMarker marker);

    // A token of `BuildFileToken`; `end` is the index in the line just past
    // the token's last character (the '<' of a broken tag).
    void OnToken(BuildFileToken token, int end);

    // Character data from line[start] up to line[end]: a run of text between
    // the markup, or the characters of a CDATA section (`cdata`).
    void OnChars(string line, int start, int end, bool cdata);
}
