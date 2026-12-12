using System.CommandLine;
using Sy11a.Cli;
using Sy11a.Deps.Mirror;

namespace Sy11a.Deps.Cli;

internal static class CliRoot
{
    // Every date the gate uses comes from this clock (plan ruling "The clock
    // in tests"); the command line has no "now" option. `scan` reads it in
    // this slice; the rules of the later slices read it too. The mirror
    // options ride along the same way: `mirror update` runs on them, and
    // the command line has no option for either half of them. So do the
    // host options: `host` and `check` read the platform through them.
    public static RootCommand Build(TimeProvider time, MirrorOptions mirror, HostOptions host)
    {
        return CliRootShape.Build(
            "sy11a-deps: known vulnerabilities in dependencies and the platform",
            CheckCommand.Build(time, mirror, host),
            HostCommand.Build(time, mirror, host),
            ScanCommand.Build(time, mirror, host),
            MirrorCommand.Build(time, mirror));
    }
}
