namespace Sy11a.Deps.Cli;

// One mirror source as the document carries it (case 0011 R-063): the
// source's name, and — after a freshness check that passed — when it
// was fetched and how old it is; a source the enumeration could not
// read after all carries the problem instead, never a silence. A
// record, because the source is data with value equality.
internal sealed record ScanMirrorSource(string Name, DateTimeOffset? FetchedAt, long? AgeHours, string? Problem);
