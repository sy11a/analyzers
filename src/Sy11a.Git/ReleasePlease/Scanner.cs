// Port of @conventional-commits/parser 0.4.1 (ISC License,
// Copyright (c) 2020, Contributors), lib/scanner.js.
// The full licence text is in THIRD-PARTY-NOTICES.md.

using System.Globalization;

namespace Sy11a.Git.ReleasePlease;

// The scanner of the grammar: it walks the text, keeps the position and
// builds the nodes. Every method is the port of the JavaScript method of the
// same name.
internal sealed class Scanner
{
    private readonly string _text;
    private SourcePosition _pos;

    public Scanner(string text)
    {
        _text = text;
        _pos = new SourcePosition(1, 1, 0);
    }

    // `eof`: the text is consumed.
    public bool Eof()
        => _pos.Offset >= _text.Length;

    // `next`: the next token - `n` characters long when `n` is given - and the
    // scanner moves over it.
    public string Next(int n = 0)
    {
        string token = n is not 0 ? JsText.Substring(_text, _pos.Offset, _pos.Offset + n) : Peek();
        _pos.Offset += token.Length;
        _pos.Column += token.Length;
        if (CharChecks.IsNewline(token))
        {
            _pos.Line++;
            _pos.Column = 1;
        }

        return token;
    }

    // `peek`: the next token, without moving the scanner. A CR LF is one
    // token.
    public string Peek()
    {
        string token = JsText.CharAt(_text, _pos.Offset);
        if (token == CharChecks.Cr && JsText.CharAt(_text, _pos.Offset + 1) == CharChecks.Lf)
        {
            token += CharChecks.Lf;
        }

        return token;
    }

    // `peekLiteral`: the text at the scanner is the literal.
    public bool PeekLiteral(string literal)
    {
        string str = JsText.Substring(_text, _pos.Offset, _pos.Offset + literal.Length);
        return string.Equals(literal, str, StringComparison.Ordinal);
    }

    // `position`: a copy of the position of the scanner.
    public SourcePosition Position()
        => new(_pos.Line, _pos.Column, _pos.Offset);

    // `rewind`: the scanner moves to the position, the very object of the
    // position: a node that starts there drifts with the scanner afterwards.
    public void Rewind(SourcePosition pos)
        => _pos = pos;

    // `enter`: a node with a value.
    public AstNode Enter(string type, string content)
    {
        SourcePosition start = Position();
        return new AstNode(type, content, start);
    }

    // `enter`: a node with children.
    public AstNode Enter(string type, List<AstNode> content)
    {
        SourcePosition start = Position();
        return new AstNode(type, content, start);
    }

    // `exit`: the node ends where the scanner is.
    public AstNode Exit(AstNode node)
    {
        node.End = Position();
        return node;
    }

    // `abort`: the message of the error of the token that was not expected.
    // The scanner rewinds to the start of the node, as the JavaScript does.
    public string Abort(AstNode node, string?[]? expectedTokens = null)
    {
        string position = string.Create(CultureInfo.InvariantCulture, $"{_pos.Line}:{_pos.Column}");
        string validTokens = expectedTokens is null ? $"<{node.Type}>" : JoinTokens(expectedTokens);
        string message = Eof()
            ? $"unexpected token EOF at {position}, valid tokens [{validTokens}]"
            : $"unexpected token '{Peek()}' at {position}, valid tokens [{validTokens}]";
        Rewind(node.Start);
        return message;
    }

    // `expectedTokens.filter(Boolean).join(', ')`: the empty tokens are
    // dropped, as the JavaScript drops the false ones.
    private static string JoinTokens(string?[] expectedTokens)
    {
        List<string> tokens = [];
        foreach (string? token in expectedTokens)
        {
            if (!string.IsNullOrEmpty(token))
            {
                tokens.Add(token);
            }
        }

        return string.Join(", ", tokens);
    }
}
