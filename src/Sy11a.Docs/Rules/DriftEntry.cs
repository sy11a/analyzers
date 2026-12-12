namespace Sy11a.Docs.Rules;

// One file of the drift between the two start sets: the path of it, the
// number of its bytes and the side it is on.
internal sealed record DriftEntry(string Path, int Bytes, DriftSide Side);
