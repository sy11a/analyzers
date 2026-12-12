namespace Sy11a.Gate;

// The refusal of the contents ownership walk (TrustedFind, moved from
// Sy11a.Lint with it by #1369 S3-1; #1220, #1426): the message worded
// after the caller's subject, the failure that caused it (a drain of
// find's output that failed), and the first entry the find printed - the
// raw path, for a caller that names its owner and mode - or null when the
// find could not answer.
internal sealed record ContentsOwnershipFinding(string Message, Exception? Failure, string? Entry);
