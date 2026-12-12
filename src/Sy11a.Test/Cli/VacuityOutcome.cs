namespace Sy11a.Test.Cli;

internal enum VacuityOutcome
{
    // The row (enough of its data rows) fails on the base: it shows the change.
    Shows,

    // Passes on the base and is not marked.
    Vacuous,

    // Passes on the base and carries a Pins marker.
    Pinned,

    // Carries a Pins marker but fails on the base.
    PinnedMarkerNotNeeded,

    // The base run is not evidence.
    Unrun,
}
