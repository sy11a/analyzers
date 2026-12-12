using Sy11a.Gate;

namespace Sy11a.Deps.Mirror;

// The mirror's own gate error id (case 0011 R-020, R-022): a mirror source
// that could not be fetched or is missing, unreadable or too old. The
// mirror reports it under its own name because it must not depend on the
// command line layer — the manifest's edge runs `DepsCli` -> `DepsMirror`,
// one way — so the literal lives here and `GateErrors.Mirror` points to
// it: one id, one home.
internal static class MirrorErrors
{
    public const string Mirror = "SYV-MIRROR";

    // The problem of a channel the mirror has no source for — the
    // reader's, when the index does not list a requested channel, and
    // the Cli's, when a channel the rules looked for is missing from the
    // catalog: one wording, one home. The channel name is the request's
    // own text, so it goes through `ShownText` (review 1.2-r1, item 7).
    public static string NoSource(string channel)
        => $"{ShownText.Of(channel)}: no mirror source for the channel";
}
