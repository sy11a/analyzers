namespace Sy11a.Arch.Cli;

// One project-to-project reference (#1369 S2b), by the target's Id in the
// same result.
internal sealed record LoadResultProjectReference(int ProjectId, IReadOnlyList<string> Aliases, bool EmbedInteropTypes);
