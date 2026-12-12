namespace Sy11a.Gate;

// One line a 0006 step 4 R-042 guard refusal names: its 1-based line
// number in the profile's `profile.globalconfig` and the message the
// gate surfaces. The record is immutable, so callers can hand it back
// up the chain without a defensive copy.
public sealed record ProfileGuardRefusal(int Line, string Message);