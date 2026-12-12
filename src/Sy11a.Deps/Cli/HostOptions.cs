using Sy11a.Deps.Inputs;

namespace Sy11a.Deps.Cli;

// What one `host` run reads its platform through (case 0011 slice 1.3):
// the run reads the dotnet that runs the tool, root and all (R-061), and
// the command line has no option for that — so this record is the test
// seam: a test passes a listing of its own, the way it passes its own
// mirror options. The delegate may throw `PlatformUnreadableException`;
// that stays the SYV-HOST path of `HostCommand`.
internal sealed record HostOptions(Func<PlatformListing> ReadPlatform)
{
    // The deadline of one listing command of the platform read: a local
    // `dotnet --list-runtimes` answers in well under a second, so sixty
    // seconds each is generous and only a wedged dotnet meets it.
    private static readonly TimeSpan _platformReadTimeout = TimeSpan.FromSeconds(60);

    // What a real run uses: the root resolved from the tool's own
    // runtime, never PATH, read whole or not at all.
    public static HostOptions Default()
        => new(static () => DotnetListing.Read(DotnetRoot.Resolve(), _platformReadTimeout));
}
