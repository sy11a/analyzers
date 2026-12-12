namespace Sy11a.Test.Cli;

// Why a row's base run is not evidence (SYT-VACUITY-UNRUN). None of these may ever count as "fails on base".
internal enum VacuityUnrunKind
{
    BuildFailed,
    MissingFromTrx,
    NotExecuted,
    BrokenClass,
    LargeTier,
    TimeGuard,
}
