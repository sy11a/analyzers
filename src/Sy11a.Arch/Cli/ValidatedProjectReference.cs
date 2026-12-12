using System.Collections.Immutable;

namespace Sy11a.Arch.Cli;

// A project reference of a validated load result (#1369 S2b), by the
// target's result Id (known, and with no cycle through it).
internal sealed record ValidatedProjectReference(int ProjectId, ImmutableArray<string> Aliases, bool EmbedInteropTypes);
