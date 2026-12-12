namespace Sy11a.Deps.Inputs;

// The answer of one git command: the exit code and the two streams. A git
// that could not be started at all is exit code -1 with the reason in
// StandardError, so a caller that reads only the code and the streams sees
// every way a command can end.
internal sealed record GitResult(int ExitCode, string StandardOutput, string StandardError);
