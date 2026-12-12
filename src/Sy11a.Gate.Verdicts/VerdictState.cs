namespace Sy11a.Gate.Verdicts;

// One operator verdict's outcome against the head compilations (case 0006
// R-081): `Valid` keeps the finding covered, `Gone` means the symbol no
// longer exists, `Changed` means the symbol exists but the body hash no
// longer matches (a reformat keeps it; a token change expires it).
// `WarnsInProfileMode` is set by `VerdictApplication.Apply` only: the verdict is for a
// rule that warns in profile mode, whose findings never fail and so are never
// accepted, so the entry accepts nothing and is listed as expired (#512 item 4).
public enum VerdictState
{
    Valid,
    Gone,
    Changed,
    WarnsInProfileMode,
}