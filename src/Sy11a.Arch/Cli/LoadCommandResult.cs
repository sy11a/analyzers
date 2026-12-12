using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Arch.Cli;

internal abstract record LoadCommandResult
{
    // `ManifestPath` is the file `Manifest` was read from: `<repositoryRoot>/architecture.yaml`, or the
    // workspace's `architecture.yaml` in profile mode (case 0006 R-050).
    internal sealed record Ready(
        LoadedSolution Loaded,
        ArchitectureManifest Manifest,
        string ManifestPath,
        UseCollection Uses) : LoadCommandResult;

    // `ProblemId` is the tool-problem id the failure maps to
    // (SY-LOAD, SY-MANIFEST, SY-POLICYVERSION today). `Message` is the
    // full stderr line a caller prints verbatim, so it carries the
    // `sy11a-arch: <id>: <detail>` prefix already.
    internal sealed record Failed(int ExitCode, string ProblemId, string Detail) : LoadCommandResult
    {
        public string Message => $"sy11a-arch: {ProblemId}: {Detail}";
    }
}