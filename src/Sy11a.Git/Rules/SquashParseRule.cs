using System.Globalization;
using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.ReleasePlease;

namespace Sy11a.Git.Rules;

internal sealed class SquashParseRule : IGitRule
{
    private const string RuleId = "SYG0103";

    // The id of the problem of a parse that could not answer: the parse of
    // the squash message ran out of time or of stack.
    private const string ParseProblemId = "SYG-PARSE";
    private const string SquashSha = "0000000000000000000000000000000000000000";
    private const int MaxQuotedLineLength = 120;

    // The outer bounds of the parse, outside the timeout of the regular
    // expression: the longest squash message the gate parses (GitHub caps a
    // body at 65,536 characters; `--body-file` has no cap of its own) and the
    // time the parse of one message may take in all, in seconds.
    internal const int MaxMessageLength = 1_048_576;
    private const int ParseBudgetSeconds = 10;
    private const string DoText =
        "rewrite the line; do not start a body line with `word(`; put the token in backticks after a word; `BEGIN_COMMIT_OVERRIDE` is a last resort and no tool writes it";

    private const string TitleDoText =
        "rewrite the title as `type(scope): subject` with a subject; the title is the first line of the squash message";

    private readonly TimeSpan _parseBudget;

    public SquashParseRule()
        : this(TimeSpan.FromSeconds(ParseBudgetSeconds))
    {
    }

    // The budget is a seam for the tests: a budget of a few milliseconds
    // makes the time bound reachable with a message that is quick to build.
    internal SquashParseRule(TimeSpan parseBudget)
        => _parseBudget = parseBudget;

    public RuleInfo Info { get; } = new(
        Id: RuleId,
        Title: "squash message release-please cannot parse",
        FullDescription: null,
        HelpUri: null,
        Why: "#606, #561 and #439 were squash-merged with bodies release-please could not parse; each was dropped from the changelog and the version with only a debug log",
        Do: DoText,
        Not: "do not add `BEGIN_COMMIT_OVERRIDE` to make it pass");

    public RuleInputs Needs => RuleInputs.PullRequestText;

    public Task<RuleOutcome> CheckAsync(RunContext context, CancellationToken ct)
    {
        if (!context.ReleasePlease)
        {
            return Task.FromResult(RuleOutcome.Clean);
        }

        PullRequestText pullRequest = context.Change.PullRequest!;
        string squashMessage = pullRequest.Title + "\n\n" + pullRequest.Body;
        ReleasePleaseCommit commit = new(SquashSha, squashMessage, pullRequest.Body);

        if (squashMessage.Length > MaxMessageLength)
        {
            return Task.FromResult(RuleOutcome.ProblemOf(
                ParseProblemId,
                $"the squash message has {squashMessage.Length} characters; the gate parses at most {MaxMessageLength}"));
        }

        ParseResult result;
        try
        {
            result = ReleasePleaseCommits.ParseConventionalCommits([commit], new ParseDeadline(_parseBudget));
        }
        catch (TimeoutException error)
        {
            return Task.FromResult(TimeProblem(error.Message));
        }
        catch (InsufficientExecutionStackException error)
        {
            return Task.FromResult(RuleOutcome.ProblemOf(
                ParseProblemId,
                $"the parse of the squash message ran out of stack: {error.Message}"));
        }

        if (result.Drops.Count > 0)
        {
            return Task.FromResult(DropOutcome(result.Drops[0], commit, pullRequest));
        }

        // There is no branch for "no drop and no commit": the message always
        // holds "\n\n", so `SplitMessages` returns at least one part, and
        // every part either throws (a drop) or yields the commit of the
        // header, which the filter keeps.
        return Task.FromResult(RuleOutcome.Clean);
    }

    // The problem of a parse that ran out of time: the regular expression of
    // the split timed out, or the budget of the whole parse was used up.
    private static RuleOutcome TimeProblem(string detail)
        => RuleOutcome.ProblemOf(ParseProblemId, $"the parse of the squash message did not finish in time: {detail}");

    // The finding of a part of the message release-please could not read: the
    // line of the message the parser threw on, and the text of that line.
    private static RuleOutcome DropOutcome(
        ParseDrop drop,
        ReleasePleaseCommit commit,
        PullRequestText pullRequest)
    {
        if (string.Equals(drop.Error, CommitParser.DepthBoundMessage, StringComparison.Ordinal))
        {
            // The body is deeper than the parser of release-please reads: the
            // error names no line, so the finding sits on the first line of
            // the body and says what the parser could not read.
            return FindingOutcome(
                new SubjectLocation("body", 1),
                $"{CommitParser.DepthBoundMessage}. {DoText}",
                pullRequest);
        }

        string parsedText = ReleasePleaseCommits.PreprocessCommitMessage(commit);
        bool usesOverride = !string.Equals(parsedText, commit.Message, StringComparison.Ordinal);
        SubjectLocation location = LocationOfDrop(drop, parsedText, pullRequest.Body, usesOverride);
        string line = location.Subject is "title" ? pullRequest.Title : pullRequest.Body;
        string failingLine = LineAt(line, location.Line);
        string advice = location.Subject is "title" ? TitleDoText : DoText;
        return FindingOutcome(
            location,
            $"release-please cannot parse the squash message: {Quote(failingLine)}. {advice}",
            pullRequest);
    }

    // The one finding of a squash message release-please cannot read.
    private static RuleOutcome FindingOutcome(SubjectLocation location, string message, PullRequestText pullRequest)
        => new([FindingFor(location, message, pullRequest)], [], GitHubUnavailable: null);

    private static SubjectLocation LocationOfDrop(
        ParseDrop drop,
        string parsedText,
        string body,
        bool usesOverride)
    {
        int line = ErrorLine(drop.Error);
        int partIndex = parsedText.IndexOf(drop.Part, StringComparison.Ordinal);
        if (partIndex < 0)
        {
            partIndex = 0;
        }

        // The parser trims the part before it counts lines, so its line 1 is
        // the first line that is not blank: move past the leading white
        // space of the part (a nested part starts behind a marker line).
        while (partIndex < parsedText.Length && JsText.IsWhiteSpace(parsedText[partIndex]))
        {
            partIndex++;
        }

        line += NewlinesBefore(parsedText, partIndex);

        if (usesOverride)
        {
            // The override text is trimmed, so its first line is not the first
            // line of the body: the line of the body where the trimmed text
            // starts is the line of the override plus the lines of the body
            // before it.
            return new SubjectLocation("body", line + OverrideOffset(body));
        }

        return line <= 2
            ? new SubjectLocation("title", 1)
            : new SubjectLocation("body", line - 2);
    }

    // The number of the lines of the body of the pull request before the text
    // of the override: the override is the text between the markers, trimmed
    // as `PreprocessCommitMessage` trims it, so it starts at the first
    // character of the body that is not white space after the marker.
    private static int OverrideOffset(string body)
    {
        int markerIndex = body.IndexOf(ReleasePleaseInput.BeginCommitOverride, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return 0;
        }

        int start = markerIndex + ReleasePleaseInput.BeginCommitOverride.Length;
        int end = OverrideEnd(body, start);

        // The trim of the JavaScript drops the white space at both ends.
        while (start < end && JsText.IsWhiteSpace(body[start]))
        {
            start++;
        }

        return NewlinesBefore(body, start);
    }

    // The end of the text of the override: the first end marker after the
    // begin marker, or the next begin marker, as the splits of the JavaScript
    // do.
    private static int OverrideEnd(string body, int start)
    {
        int end = body.Length;
        int endMarker = body.IndexOf(ReleasePleaseInput.EndCommitOverride, start, StringComparison.Ordinal);
        if (endMarker >= 0)
        {
            end = endMarker;
        }

        int beginMarker = body.IndexOf(ReleasePleaseInput.BeginCommitOverride, start, StringComparison.Ordinal);
        if (beginMarker >= 0 && beginMarker < end)
        {
            end = beginMarker;
        }

        return end;
    }

    private static int ErrorLine(string error)
    {
        const string marker = " at ";
        int markerIndex = error.LastIndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return 1;
        }

        ReadOnlySpan<char> position = error.AsSpan(markerIndex + marker.Length);
        int colon = position.IndexOf(':');
        if (colon <= 0)
        {
            return 1;
        }

        return int.TryParse(
            position[..colon],
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out int line)
            ? line
            : 1;
    }

    // The line breaks before the index, counted the way the parser counts
    // them: CR LF, a lone CR and a lone LF are one line break each.
    private static int NewlinesBefore(string text, int index)
    {
        int count = 0;
        for (int i = 0; i < index; i++)
        {
            if (IsLineBreakAt(text, i))
            {
                count++;
            }
        }

        return count;
    }

    // Whether a line break ends at the character: an LF, or a CR that no LF
    // follows (the CR of a CR LF is part of the LF's break).
    private static bool IsLineBreakAt(string text, int i)
        => text[i] is '\n' || (text[i] is '\r' && !(i + 1 < text.Length && text[i + 1] is '\n'));

    private static string LineAt(string text, int line)
    {
        if (line < 1)
        {
            return string.Empty;
        }

        int start = 0;
        for (int current = 1; current < line; current++)
        {
            int next = NextLineStart(text, start);
            if (next < 0)
            {
                return string.Empty;
            }

            start = next;
        }

        int end = start;
        while (end < text.Length && text[end] is not ('\r' or '\n'))
        {
            end++;
        }

        return text[start..end];
    }

    // The start of the line after the one that starts at the index, or -1
    // when there is none.
    private static int NextLineStart(string text, int start)
    {
        for (int i = start; i < text.Length; i++)
        {
            if (IsLineBreakAt(text, i))
            {
                return i + 1;
            }
        }

        return -1;
    }

    private static string Quote(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.Length > MaxQuotedLineLength)
        {
            trimmed = trimmed[..(MaxQuotedLineLength - 3)] + "...";
        }

        return "\"" + trimmed.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static Finding FindingFor(
        SubjectLocation location,
        string message,
        PullRequestText pullRequest)
    {
        return MessageFinding.Create(
            ruleId: RuleId,
            subject: location.Subject,
            line: location.Line,
            message: message,
            fixSafety: location.Subject is "title" ? "needs-operator" : "safe",
            fixCommand: location.Subject is "title" ? TitleFixCommand(pullRequest) : FixCommand(pullRequest),
            fixSharedRef: false);
    }

    // The command that changes the title of the pull request: the title is
    // the writer's to write, so the command carries a placeholder.
    private static string TitleFixCommand(PullRequestText pullRequest)
        => MessageFinding.PullRequestEdit(pullRequest, "--title " + ShellQuote.Quote("<title>"));

    // The command that changes the body of the pull request.
    //
    // The planned form of the rule differs: a pull request that does not
    // exist yet has no body to change, so the command asks the writer to
    // pass the text again instead of creating a pull request.
    private static string FixCommand(PullRequestText pullRequest)
    {
        return pullRequest.Number is null
            ? "edit the --body-file text, then pass it again"
            : MessageFinding.PullRequestEdit(pullRequest, "--body-file <file>");
    }

    private readonly record struct SubjectLocation(string Subject, int Line);
}
