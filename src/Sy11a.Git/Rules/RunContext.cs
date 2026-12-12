using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Settings;

namespace Sy11a.Git.Rules;

// What a rule sees when it runs: the change under check, the point of the
// run's life, the reader of GitHub and whether GitHub answered at all,
// and the root of the repository under check - the rules that read the
// repository's git objects need it.
//
// `GitHubAvailable` is false when the run went on without GitHub (R-011);
// the reason it gives is the reason the report names.
internal sealed record RunContext(
    GitChange Change,
    GatePoint Point,
    IGitHubReader GitHub,
    bool GitHubAvailable,
    string RepositoryRoot)
{
    // The reason a GitHub that is not there is not there, when the caller
    // knows no better.
    public const string DefaultGitHubReason = "GitHub could not be reached";

    // The reason a rule that needs GitHub gets when there is none.
    public string GitHubUnavailableReason { get; init; } = DefaultGitHubReason;

    public IGitReader? Git { get; init; }

    public bool ReleasePlease { get; init; }

    // Whether the branch of the change is already pushed (R-032): the fix
    // of a branch name renames a ref, so it is safe only while the branch
    // has never been pushed.
    public bool BranchPushed { get; init; }

    // The settings of the 'git' section, as the repository file set them.
    // A context without them holds the defaults of the section.
    public GateSettings Settings { get; init; } = GateSettings.Defaults(GitSettings.Section);

    // The dialect of the repository under check (R-020, R-030, R-031): the
    // settings file names it, and the conventional dialect is the default.
    public string Dialect => Dialects.DialectOf(Settings.GetChoice(GitSettings.DialectKey));
}
