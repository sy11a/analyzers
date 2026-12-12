namespace Sy11a.Gate;

// A signal that is listed but does not gate. Path is a file path or a subject
// name; Line 0 means the signal has no line.
public sealed record AdvisorySignal(string Kind, string? Path, int Line, string Message, string? Detail);
