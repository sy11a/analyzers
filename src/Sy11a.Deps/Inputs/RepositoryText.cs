namespace Sy11a.Deps.Inputs;

// A repository value carried into a message (review 1.4, item 6): the
// one quoting the refusals of the head read shares — a value, a
// path, a name — cut to at most 80 characters, ellipsis included, so
// one hostile piece cannot swamp the line. The cap is short because a
// refusal composes several pieces around its reason, and a cap
// applied to the whole composed message once cut the reason off the
// end whenever a quoted value filled it; the pieces are cut instead,
// and the CLI boundary cleans the composed line without cutting it.
// Cleaning control characters stays with the CLI caller. The gate's
// own tree-listing rules quote a path through the gate's sanitiser
// instead, for they are the gate's message and not this one's.
internal static class RepositoryText
{
    // The cap of one quoted piece, paths included: 80 characters is
    // far beyond any honest moniker or file name, and leaves a
    // composed message of several pieces room for its locations and
    // its reason.
    private const int MaxQuotedLength = 80;

    // A repository value carried into a message: whole when it fits
    // the cap, else cut one character short of it with a trailing
    // ellipsis, never splitting a surrogate pair, so the result,
    // ellipsis included, fits the cap.
    public static string Quoted(string value)
    {
        if (value.Length <= MaxQuotedLength)
        {
            return value;
        }

        int cut = MaxQuotedLength - 1;
        if (char.IsHighSurrogate(value[cut - 1]))
        {
            cut--;
        }

        return value[..cut] + "…";
    }
}
