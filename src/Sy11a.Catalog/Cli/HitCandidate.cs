namespace Sy11a.Catalog.Cli;

internal sealed record HitCandidate(
    string Repository,
    string Path,
    int Line,
    int Column,
    int Ordinal);