using System.Collections.Immutable;

namespace Sy11a.Arch.Cli;

// A metadata reference of a validated load result (#1369 S2b).
internal sealed record ValidatedMetadataReference(string Path, ImmutableArray<string> Aliases, bool EmbedInteropTypes);
