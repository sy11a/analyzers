namespace Sy11a.Test.Cli;

// The result of a StrykerInstaller.EnsureInstalledAsync call (0002 M4 T41, R-090).
// Either the absolute path of the installed dotnet-stryker executable and its
// version folder (the directory StrykerInstaller caches under
// <cache>/sy11a-test/stryker/<version>/; IsSuccess), or a failure message
// that the caller (T42's mutate) maps to exit code 2. The installer never
// throws for the four expected failure modes; cancellation still propagates
// as OperationCanceledException. `VersionDirectory` lives on this record so
// StrykerRunner can ro-bind the version folder inside the small-tier sandbox
// without walking up from the executable path.
internal sealed record StrykerInstallResult(string? ExecutablePath, string? VersionDirectory, string? FailureMessage)
{
    public bool IsSuccess => ExecutablePath is not null && VersionDirectory is not null;

    public static StrykerInstallResult Ok(string executablePath, string versionDirectory) =>
        new(executablePath, versionDirectory, FailureMessage: null);

    public static StrykerInstallResult Fail(string message) =>
        new(ExecutablePath: null, VersionDirectory: null, message);
}
