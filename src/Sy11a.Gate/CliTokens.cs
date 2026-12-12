namespace Sy11a.Gate;

/// <summary>
/// The tokens of a gate tool's command line: <see cref="OptionShapedError"/>
/// tells an option-shaped token from a path, so that a tool whose positional
/// argument is a path does not read an unknown option as a path. The helper
/// is a plain function on purpose: <c>Sy11a.Gate</c> takes no dependency on
/// System.CommandLine: a tool calls it on the value its own parser read, and
/// on the tokens of the command line when the place of the value in it
/// matters.
/// </summary>
public static class CliTokens
{
    // The bare '--': the escape that ends the options of the command line.
    private const string Escape = "--";

    /// <summary>
    /// The error of a token that is shaped like an option, and null when the
    /// token is not option-shaped. A gate tool calls the function on the
    /// parsed value of a positional path argument and exits 2 (R-002) with
    /// the error, instead of checking a directory named after the unknown
    /// option. A token of one character ('-') is not option-shaped: it stays
    /// a path. The tokens of the command line are the list the tool read: the
    /// bare <c>--</c> ends the options, the escape itself is consumed, and a
    /// token behind it is a value, not an option (#836). The list is optional:
    /// a token alone does not show where it stood, and a path that starts
    /// with '-' is written <c>./-x</c>.
    /// </summary>
    /// <param name="token">The token to read.</param>
    /// <param name="tokens">The tokens of the command line, in the order the tool read them, or null when the caller has no command line.</param>
    /// <returns>The error of the token, or null when the token is not option-shaped.</returns>
    public static string? OptionShapedError(string token, IReadOnlyList<string>? tokens = null)
    {
        ArgumentNullException.ThrowIfNull(token);

        // The escape ends the options: the bare '--' is consumed by the command line, and a token behind
        // it is a value, not an option (#836).
        if (tokens is not null && (token is Escape || IsValue(tokens, token)))
        {
            return null;
        }

        if (token.Length <= 1 || token[0] is not '-')
        {
            return null;
        }

        string shown = ShownText.Of(token);
        return "unknown option '" + shown + "' (a path that starts with '-' is written ./" + shown + ")";
    }

    // The token that stands behind the bare '--' of the command line: the
    // escape ends the options, and the tokens from there on are values. The
    // token the tool read is the first one of the list that holds it, so a
    // token that stands before the escape keeps the refusal.
    private static bool IsValue(IReadOnlyList<string> tokens, string token)
    {
        int escape = -1;
        int value = -1;

        for (int i = 0; i < tokens.Count; i++)
        {
            string candidate = tokens[i];

            if (candidate is Escape && escape < 0)
            {
                escape = i;
            }

            if (string.Equals(candidate, token, StringComparison.Ordinal) && value < 0)
            {
                value = i;
            }
        }

        return escape >= 0 && value > escape;
    }
}
