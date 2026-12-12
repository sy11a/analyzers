namespace Sy11a.Git.ReleasePlease;

// The character codes of the grammar (codes.js) and the character classes of
// the grammar (type-checks.js).
internal static class CharChecks
{
    public const string Cr = "\u000d";

    public const string Lf = "\u000a";

    public const string Zwnbsp = "\ufeff";

    public const string Tab = "\u0009";

    public const string Vt = "\u000b";

    public const string Ff = "\u000c";

    public const string Sp = "\u0020";

    public const string Nbsp = "\u00a0";

    /*
    * <whitespace>   ::= <ZWNBSP> | <TAB> | <VT> | <FF> | <SP> | <NBSP> | <USP>
    */
    public static bool IsWhitespace(string token)
        => token is Zwnbsp or Tab or Vt or Ff or Sp or Nbsp;

    /*
    * <newline>      ::= <CR>? <LF>
    */
    public static bool IsNewline(string token)
        => JsText.CharAt(token, 0) is Cr or Lf;

    /*
    * <parens>       ::= "(" | ")"
    */
    public static bool IsParens(string token)
        => token is "(" or ")";
}
