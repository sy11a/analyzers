namespace Sy11a.Test.Cli;

// The seam StrykerInstaller uses to run the 'dotnet tool install' command
// (arguments, working directory, environment, cancellation) - 0002 M4 T41, R-090.
// The default shells out to the real dotnet via DotnetHost; a test can supply a
// fake that records the call and returns a fixed (exit, output) pair.
internal delegate Task<StrykerToolInstallResult> StrykerToolInstaller(
    IReadOnlyList<string> arguments,
    string workingDirectory,
    IReadOnlyDictionary<string, string> environment,
    CancellationToken cancellationToken);
