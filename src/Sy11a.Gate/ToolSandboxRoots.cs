namespace Sy11a.Gate;

// The roots ToolSandboxPlan.Resolve checked: the real $HOME, the repository,
// the run directory, the run's packages folder (ToolPackages.RunFolder,
// #1369 S3) and the trusted dotnet's real directory, each a full path
// without a trailing separator; and the host packages root
// (ToolPackages.HostRoot, its real path, the one ToolHostPackagesRoot binds
// read-only), carried for its pin (ToolSandboxPlan.PackagesPins, #1369 S3-1);
// and the tool's sandboxes as the host root's refusals name them
// (ToolPackages.Sandboxes, #1519).
internal sealed record ToolSandboxRoots(
    string Home,
    string Repository,
    string Run,
    string RunFolder,
    string Sdk,
    string HostRoot,
    string Sandboxes);
