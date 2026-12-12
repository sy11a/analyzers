using Sy11a.Gate;

namespace Sy11a.Arch.Cli;

// One run of the load child (#1369 S2b): the resolved entry files, the
// working directory and the repository of the load, the profile-mode global
// properties, the load's one sandbox decision (null bwrap: an unsupported
// platform, ruling Q1) and the load's packages (#1369 S3, ToolPackages:
// the run's packages folder the restores wrote and the host's packages
// root, NuGet's fallback folder; null off Linux: the host's own folder
// applies), and the deadline of the
// child (null: LoadChildProcess.LoadDeadline), and the profile workspace of
// a `--workspace` run, which the load sandbox binds read-only (#1447,
// ProfileWorkspaceBind; null outside profile mode).
internal sealed record LoadChildInvocation(
    IReadOnlyList<string> EntryFiles,
    string WorkingDirectory,
    string RepositoryRoot,
    IReadOnlyDictionary<string, string>? GlobalProperties,
    string? BubblewrapPath,
    ToolPackages? Packages,
    string? Workspace,
    TimeSpan? Deadline = null);
