namespace Sy11a.Gate;

// The token sets the gates check a text against: whether a text
// carries one of a set of tokens, the caller saying how a token is
// carried — a token that starts the text, or one that sits anywhere
// in it — and how the two are compared. One place, so the gates that
// ask the same question of a text ask it the one way.
public static class TextTokens
{
    // Whether the text carries one of the tokens: the tokens are
    // asked in the order the caller gives them, and the first one the
    // text carries answers yes. The test is the caller's own — the
    // text and the token, compared the way the caller names it.
    public static bool CarriesAny(string text, IReadOnlyList<string> tokens, Func<string, string, bool> carries)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(carries);

        foreach (string token in tokens)
        {
            if (carries(text, token))
            {
                return true;
            }
        }

        return false;
    }
}
