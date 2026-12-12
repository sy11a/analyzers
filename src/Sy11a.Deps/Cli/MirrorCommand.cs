using System.CommandLine;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Cli;

// `sy11a-deps mirror update` (case 0011 R-020): the one command that uses
// the network for advisories. It downloads the release index, every
// channel's releases.json as that index lists it and the KEV feed into
// the user's cache, one source at a time; each success is one stdout
// line, each failure one stderr line, and any failure exits 2.
internal static class MirrorCommand
{
    public static Command Build(TimeProvider time, MirrorOptions mirror)
    {
        Command update = new("update", "Download the mirror sources into the user's cache (case 0011 R-020)");
        // The console's writers are read when the action runs, not when the
        // command tree is built (#1229): a redirect of the console in between
        // is the one the run writes to.
        update.SetAction(MirrorUpdate.Invocation<ParseResult>(mirror, time, static () => Console.Out, static () => Console.Error));

        // The bare `mirror` names nothing to download: System.CommandLine
        // turns a command without an action into a parse error, so it exits
        // 2 instead of succeeding with nothing done.
        return new Command("mirror", "The offline advisory and release mirror")
        {
            update,
        };
    }
}
