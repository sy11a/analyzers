namespace Sy11a.Arch.Cli;

// The result of `ArchCommandTarget.ResolveAsync`: the load outcome
// (Failed or Ready), the working directory file arguments resolve
// against (R-001: the current directory in both modes), the repository
// root `pack --diff` and the touched-set builder need, and the
// `Profile` flag (R-050).
internal sealed record ArchLoadedContext(
    LoadCommandResult Result,
    string WorkingDirectory,
    string RepositoryRoot,
    bool Profile);
