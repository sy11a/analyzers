namespace Sy11a.Gate.Verdicts;

// A symbol's stable identity in the verdict table: the documentation comment
// ID Roslyn assigns to the member, and the SHA-256 prefix of the member's
// body. The hash is the gate's expiry signal (case 0006 R-081); the ID is
// the gate's lookup signal (case 0006 R-080).
public sealed record SymbolKey(string Symbol, string BodyHash);