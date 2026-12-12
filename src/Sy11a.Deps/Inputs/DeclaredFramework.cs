namespace Sy11a.Deps.Inputs;

// One declared target framework (case 0011 R-001): the moniker exactly as
// written — lower-casing and channel mapping are the rules' job — with
// the file and the line its text is written at, where a SYV0022 finding
// points (plan ruling "Where a SYV0022 finding points"): the element
// when the value is its literal, the definition that supplied the text
// when it came from a `$(Name)`.
internal sealed record DeclaredFramework(string Moniker, string Path, int Line);
