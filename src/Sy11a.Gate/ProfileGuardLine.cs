namespace Sy11a.Gate;

// One accepted `key = value` line of a profile with the reason comment directly above it (null when there is none),
// as `ProfileGuard.Lines` parses it.
public sealed record ProfileGuardLine(string? Reason, string Key, string Value);
