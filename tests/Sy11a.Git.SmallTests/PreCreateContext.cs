using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// The <see cref="RunContext"/> most rule tests run in: the pre-create point, a GitHub that knows no pull request and is
/// reachable, the given git reader and settings (the defaults of the section when none are given).
/// </summary>
internal static class PreCreateContext
{
    public static RunContext For(
        GitChange change,
        IGitReader? git = null,
        GateSettings? settings = null,
        string? repositoryRoot = null)
    {
        RunContext context = new(
            change,
            GatePoint.PreCreate,
            new FakeGitHubReader(GitHubAnswer<PullRequestText>.NotFound),
            GitHubAvailable: true,
            repositoryRoot ?? TestRepositoryRoot.None)
        {
            Git = git,
        };
        return settings is null ? context : context with { Settings = settings };
    }
}
