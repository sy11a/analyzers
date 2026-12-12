using Sy11a.Gate;
using Sy11a.Gate.Settings;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// What the tests of SYG0114 to SYG0116 share (0010 R-068 to R-070): a head written as text, the run of one rule over a
/// range, and the subjects of its findings. A head is written as tracked paths separated by <c>,</c> and blobs as
/// <c>path=text</c> pairs separated by <c>|</c>; a blob's path is tracked too.
/// </summary>
internal static class GeneratedOutputRuleSupport
{
    public static CancellationToken Token => TestContext.Current.CancellationToken;

    // The rule of an id: the three rules of the generated set.
    public static IGitRule RuleOf(string ruleId)
    {
        return ruleId switch
        {
            "SYG0114" => new GeneratedIgnoredRule(),
            "SYG0115" => new GeneratedTrackedRule(),
            "SYG0116" => new EditorExcludesRule(),
            _ => throw new ArgumentOutOfRangeException(nameof(ruleId), ruleId, "not a rule of the generated set"),
        };
    }

    // The items of a list written with the separator; an empty text is an empty list.
    public static string[] Split(string text, char separator)
        => text.Length is 0 ? [] : text.Split(separator);

    // A head: the tracked paths, and the blobs whose texts git gives.
    public static FakeGitReader Head(string tracked, string blobs)
    {
        Dictionary<string, string> files = [with(StringComparer.Ordinal)];
        List<string> paths = [.. Split(tracked, ',')];
        foreach (string blob in Split(blobs, '|'))
        {
            int equals = blob.IndexOf('=', StringComparison.Ordinal);
            paths.Add(blob[..equals]);
            files["head:" + blob[..equals]] = blob[(equals + 1)..];
        }

        return new FakeGitReader { HeadFiles = paths, Files = files };
    }

    // The settings of a git section, the defaults for an empty text.
    public static GateSettings? SettingsOf(string gitSection)
        => gitSection.Length is 0 ? null : GitSectionSettings.Load(gitSection);

    // The run of the rule over the changed paths (each modified), before the pull request is created. No rule of the set
    // asks GitHub, so none reports it unreachable.
    public static async Task<RuleOutcome> RunAsync(string ruleId, IGitReader? git, string changed, GateSettings? settings = null)
    {
        GitChange change = new(
            "feature/x",
            "origin/master",
            "base",
            "head",
            [],
            [.. Split(changed, ',').Select(static path => new ChangedPath(path, 'M'))],
            PullRequest: null);
        RuleOutcome outcome = await RuleOf(ruleId).CheckAsync(PreCreateContext.For(change, git, settings), Token);

        Assert.Null(outcome.GitHubUnavailable);
        return outcome;
    }

    // The findings of a run that ended without a problem.
    public static async Task<IReadOnlyList<Finding>> FindingsAsync(string ruleId, IGitReader git, string changed, GateSettings? settings = null)
    {
        RuleOutcome outcome = await RunAsync(ruleId, git, changed, settings);

        Assert.Null(outcome.Problem);
        return outcome.Findings;
    }

    // The problem of a run that could not answer: it carries no finding and no signal.
    public static async Task<ToolProblem> ProblemAsync(string ruleId, IGitReader git, string changed)
    {
        RuleOutcome outcome = await RunAsync(ruleId, git, changed);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
        return Assert.IsType<ToolProblem>(outcome.Problem);
    }

    // The subjects of the findings, in report order, joined with ','.
    public static string Subjects(IReadOnlyList<Finding> findings)
        => string.Join(',', findings.Select(static finding => finding.Details!.Subject));

    // The one finding with the subject.
    public static Finding FindingOf(IReadOnlyList<Finding> findings, string subject)
        => Assert.Single(findings, finding => finding.Details!.Subject == subject);
}
