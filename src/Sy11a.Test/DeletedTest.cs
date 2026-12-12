namespace Sy11a.Test;

// A test method that existed at the base ref and is gone at the head: either
// deleted outright or stripped of its [Fact]/[Theory] attribute (Removed), or
// still present in its project but disabled with Skip/SkipUnless/SkipWhen that
// the base did not have (Skipped). For Removed the path and line are the base
// file and the base line; for Skipped they are the head file and the head
// start line.
internal sealed record DeletedTest(string Key, string Path, int Line, DeletedTestReason Reason);
