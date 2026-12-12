using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// A hand-built <see cref="RunContext"/> for the type rules: a title, the paths of the diff and the state they run in.
/// </summary>
internal static class TypeRuleTestSupport
{
    public const int Number = 9;

    public static RunContext Context(
        string title,
        string[] paths,
        string branch = "feature/x",
        string state = "OPEN",
        GateSettings? settings = null,
        string? baseSha = null,
        string? headSha = null,
        string? repositoryRoot = null)
    {
        PullRequestText text = new(Number, title, "body", "master", branch, state);
        List<ChangedPath> changed = [.. paths.Select(static path => new ChangedPath(path, 'M'))];
        GitChange change = new(branch, "origin/master", baseSha ?? "base", headSha ?? "head", [], changed, text);
        return PreCreateContext.For(change, settings: settings, repositoryRoot: repositoryRoot);
    }

    public static GateSettings TextSettings(string glob)
        => GitSectionSettings.Split(["no-code-in-these-tests/**"], [glob]);
}
