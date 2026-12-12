namespace Sy11a.Test.Cli;

// The inputs of one Stryker invocation (case 0002 M4, T42). Stryker runs
// inside the test project source directory; the configuration file lives
// at `<RunTempDirectory>/stryker-config.json`; the JSON report ends up
// under `<RunTempDirectory>/out`. The Stryker tool ships under
// `StrykerVersionDirectory` (so bwrap can ro-bind it). The sandbox
// binds `RunTempDirectory` read-write (so the config file and the out/
// directory are both visible inside bwrap's tmpfs /tmp), per the lab
// L2 / R-090. The test project's tier drives the sandbox vs no-sandbox
// choice. `StrykerArguments` carries `--config-file` and `--output` as
// the absolute paths the small-tier sandbox needs; the path inside the
// sandbox equals the path outside because the bind recreates the
// per-run directory at the same path. `NuGetPackagesDirectory` is the
// host's resolved NuGet global packages folder (Sy11a.Gate HostPackagesRoot);
// the small-tier sandbox ro-binds it only when it lies strictly under a
// folder the sandbox hides (/tmp, ~/.cache or TMPDIR, #1485; never
// ~/.ssh or ~/.gnupg)
// and is disjoint from the repo and the per-run directory.
internal sealed record StrykerRunRequest(
    string StrykerExecutablePath,
    string StrykerVersionDirectory,
    IReadOnlyList<string> StrykerArguments,
    string RunTempDirectory,
    string TestProjectSourceDirectory,
    string RepositoryRoot,
    string Tier,
    string? NuGetPackagesDirectory);
