using Sy11a.Git.Rules;

namespace Sy11a.Git.Cli;

// The inputs of one `sy11a-git check` run (case 0010 R-001): the refs to
// compare, the branch name, the planned or final pull request text and the
// point of the run's life. The command line fills the defaults the house
// rules name: HEAD for the head ref and local-ci for the point.
//
// The body of the planned pull request is the text of the file the
// command line named; the command line reads it, so that a file it cannot
// read is a usage error and not a failure of the run.
//
// The root of the repository the run belongs to, or null when git named
// none (#879): such a run writes no default report — a fully qualified
// `--output` is still written, and stdout ends with the
// `sarif: none (…)` line.
internal sealed record CheckOptions(
    string? Base,
    string Head,
    string? Branch,
    string? Title,
    string? BodyText,
    int? PullRequest,
    GatePoint Point,
    string? Output,
    string? RepositoryRoot);
