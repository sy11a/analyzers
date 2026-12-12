using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// A hand-built <see cref="RunContext"/> for the naming rules: a branch, a title and the state they run in.
/// </summary>
internal static class DialectRuleTestSupport
{
    public static GateSettings BacklogSettings { get; } = GitSectionSettings.Load("{ \"dialect\": \"backlog\" }");

    public static RunContext Context(
        string? branch,
        string? title,
        bool pushed = false,
        int? number = null,
        GateSettings? settings = null,
        string state = "OPEN")
    {
        PullRequestText? text = title is null ? null : new PullRequestText(number, title, "body", "master", branch, state);
        GitChange change = new(branch, "origin/master", "base", "head", [], [], text);
        return PreCreateContext.For(change, settings: settings) with { BranchPushed = pushed };
    }
}
