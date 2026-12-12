namespace Sy11a.Gate.Tests;

/// <summary>
/// What a call wrote to the console: its exit code, standard output and standard error.
/// </summary>
internal sealed record ConsoleRun(int ExitCode, string Output, string Error);
