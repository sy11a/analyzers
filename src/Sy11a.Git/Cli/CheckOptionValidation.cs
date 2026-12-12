using System.Globalization;
using Sy11a.Gate;
using Sy11a.Git.Rules;

namespace Sy11a.Git.Cli;

internal static class CheckOptionValidation
{
    internal const string UsageProblemId = "SYG-USAGE";

    // Every combination the command line cannot serve is a gate error: the
    // report carries the problem and the run ends with exit 2.
    internal static ToolProblem? Validate(
        string? pullRequestText,
        string? title,
        string? bodyFile,
        string? pointText,
        string? baseRef,
        string? head,
        string? branch,
        out int? pullRequest,
        out GatePoint point)
    {
        pullRequest = null;
        point = GatePoint.LocalCi;

        ToolProblem? problem = ValidatePullRequestExclusion(pullRequestText, title, bodyFile)
            ?? ValidatePoint(pointText, out point)
            ?? ValidateRefs(baseRef, head, branch)
            ?? ValidateBodyFile(bodyFile);
        return problem ?? ValidatePullRequestNumber(pullRequestText, out pullRequest);
    }

    internal static ToolProblem? ValidatePullRequestExclusion(
        string? pullRequestText,
        string? title,
        string? bodyFile)
    {
        return pullRequestText is not null && (title is not null || bodyFile is not null)
            ? new ToolProblem(
                UsageProblemId,
                "--pr cannot be combined with --title or --body-file: the pull request's own text is read with gh")
            : null;
    }

    internal static ToolProblem? ValidatePoint(string? pointText, out GatePoint point)
    {
        point = GatePoint.LocalCi;
        return pointText is null || RunPointParser.TryParse(pointText, out point)
            ? null
            : new ToolProblem(
                UsageProblemId,
                $"--point must be pre-push, pre-create, local-ci or merge; got '{pointText}'");
    }

    internal static ToolProblem? ValidateRefs(string? baseRef, string? head, string? branch)
    {
        return ValidateRef("--base", baseRef)
            ?? ValidateRef("--head", head)
            ?? ValidateRef("--branch", branch);
    }

    // A ref the command line names must be a ref: a value that is empty
    // or starts with a dash names none, and the read-only guard refuses it
    // before git starts. It is a usage error, not a failure of the run.
    internal static ToolProblem? ValidateRef(string optionName, string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Length > 0 && !value.StartsWith('-', StringComparison.Ordinal))
        {
            return null;
        }

        return new ToolProblem(UsageProblemId, $"{optionName} must name a ref; got '{value}'");
    }

    internal static ToolProblem? ValidateBodyFile(string? bodyFile)
    {
        return bodyFile is not null && !File.Exists(bodyFile)
            ? new ToolProblem(UsageProblemId, $"--body-file not found: {bodyFile}")
            : null;
    }

    internal static ToolProblem? ValidatePullRequestNumber(string? pullRequestText, out int? pullRequest)
    {
        pullRequest = null;
        if (pullRequestText is null)
        {
            return null;
        }

        if (!int.TryParse(pullRequestText, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 1)
        {
            return new ToolProblem(UsageProblemId, $"--pr must be a positive number; got '{pullRequestText}'");
        }

        pullRequest = number;
        return null;
    }
}
