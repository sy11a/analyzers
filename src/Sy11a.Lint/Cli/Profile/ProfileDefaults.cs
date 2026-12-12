using System.Collections.Frozen;

namespace Sy11a.Lint.Cli.Profile;

// Profile-mode constants (case 0006). ReportsKept is R-004's N: how many
// newest check-report pairs <ws>/reports keeps. Older *-check.json /
// *-check.md files are deleted, and nothing else in the folder is touched.
internal static class ProfileDefaults
{
    internal const int ReportsKept = 20;

    // Bypasses do not affect status today; a future switch can promote a
    // pre-existing bypass that covers changed files to failing.
    internal const bool BypassesCoveringChangesFail = false;

    // A Finding or SY-BUILD message whose diagnostic id starts with any of these
    // prefixes is a build diagnostic (the compiler (CS), MSBuild itself (MSB), the
    // .NET SDK (NETSDK), or NuGet (NU1)), not an analyzer finding. Per #293 slice 1b,
    // profile mode treats any such error-level diagnostic as a sign the build did
    // not complete and reports it as SY-NOTBUILT so the run fails closed with exit 2
    // (the existing "problems win" rule). Analyzer rule ids (CA*, IDE*, MA*, RCS*,
    // VSTHRD*, SY*) never match this trigger, even at level error. The digit that
    // follows the prefix is part of the id (CS2001, MSB3026, NETSDK1064, NU1101),
    // so the prefix alone is enough to disambiguate from any analyzer id.
    internal static FrozenSet<string> BuildDiagnosticPrefixes { get; } = new[]
    {
        "CS",
        "MSB",
        "NETSDK",
        "NU1",
    }.ToFrozenSet(StringComparer.Ordinal);
}
