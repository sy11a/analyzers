namespace Sy11a.Git.Rules;

// The inputs a rule needs before it can check anything (case 0010 R-011):
// the commits of the range, the paths the range changes, the text of the
// pull request, the live state of GitHub and the branch the change is on.
//
// A rule declares what it needs; the runner skips the rule when an input
// is missing and says why in the report.
[Flags]
internal enum RuleInputs
{
    None = 0,
    Commits = 1 << 0,
    Diff = 1 << 1,
    PullRequestText = 1 << 2,
    GitHub = 1 << 3,
    Branch = 1 << 4,
}
