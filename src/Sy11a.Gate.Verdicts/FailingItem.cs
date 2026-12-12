namespace Sy11a.Gate.Verdicts;

// One failing item the profile verdict pass could not cover (case 0006
// R-080 to R-082): the original item plus, when the matcher's `keyOf`
// found a symbol key, that key so the caller can attach its `Symbol`
// and `BodyHash` to the still-failing finding (R-082). A `Key` of null
// means the matcher's `keyOf` returned null (no `.cs` file, no symbol
// lookup), and the caller leaves the finding's symbol/body hash unset.
public sealed record FailingItem<T>(T Item, SymbolKey? Key);
