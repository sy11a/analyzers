namespace Sy11a.Test;

// Why a base test counts as deleted: it is gone from its project (Removed) or
// it is still there but was disabled with Skip/SkipUnless/SkipWhen at the
// head after not being skipped at the base (Skipped).
internal enum DeletedTestReason
{
    Removed,
    Skipped,
}
