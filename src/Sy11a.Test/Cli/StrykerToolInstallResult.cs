namespace Sy11a.Test.Cli;

// The result of the tool-install seam StrykerInstaller uses to run the
// 'dotnet tool install' command (0002 M4 T41, R-090): a non-zero ExitCode is a
// failure whose message the installer carries to the caller; Output is the
// captured stdout and stderr, used for the tail in the failure text.
internal sealed record StrykerToolInstallResult(int ExitCode, string Output);
