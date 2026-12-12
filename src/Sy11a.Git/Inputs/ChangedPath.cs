namespace Sy11a.Git.Inputs;

// One path the range changes: the path, repository-relative and with '/'
// as the separator, and the status letter git's `--name-status` prints
// ('A' added, 'M' modified, 'D' deleted, 'T' the type changed, and the
// other letters git uses).
internal sealed record ChangedPath(string Path, char Status);
