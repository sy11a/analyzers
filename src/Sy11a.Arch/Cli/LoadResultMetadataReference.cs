namespace Sy11a.Arch.Cli;

// One metadata reference (#1369 S2b): the parent reads it as metadata only
// (MetadataReference.CreateFromFile), never as code.
internal sealed record LoadResultMetadataReference(int Path, IReadOnlyList<string> Aliases, bool EmbedInteropTypes);
