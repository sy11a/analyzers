// Port of release-please 17.11.2 (Apache License 2.0, Copyright 2021 Google
// LLC), src/util/commit.ts, the functions `splitMessages`,
// `preprocessCommitMessage`, `parseCommits` and `parseConventionalCommits`.
// The full licence text is in THIRD-PARTY-NOTICES.md.

using System.Text.RegularExpressions;

namespace Sy11a.Git.ReleasePlease;

// The parse path of release-please: the pre-processing of the message of a
// commit, the split of that message into the messages of the commits it
// carries, and the parse of those messages into the commits release-please
// records.
internal static class ReleasePleaseCommits
{
    // The version of release-please the port follows.
    internal const string ReleasePleaseVersion = "17.11.2";

    // The blank line that separates two conventional commits, and the header
    // of the commit that follows it:
    //
    //   /\r?\n\r?\n(?=(?:feat|fix|docs|style|refactor|perf|test|build|ci|chore|revert)(?:\(.*?\))?: )/
    //
    // The `.` of the JavaScript matches every character but the LineTerminator
    // ones, so the port writes the class of the characters it does not match.
    private const string ConventionalSplitPattern =
        @"\r?\n\r?\n(?=(?:feat|fix|docs|style|refactor|perf|test|build|ci|chore|revert)(?:\([^\n\r\u2028\u2029]*?\))?: )";

    // The longest the split regular expression runs on its own, in
    // milliseconds: the time budget of the whole parse may shorten it.
    private const int SplitTimeoutMilliseconds = 1000;

    // The regular expression of the split, with the timeout in force. It has
    // no capture group, so the split returns the parts of the message as they
    // are. The timeout is the one the gate asks for, or the time that is left
    // of the budget of the parse when that is shorter; budgetBound says that
    // the budget shortened it, so a timeout of the split is the budget's.
    private static Regex ConventionalSplitRegex(ParseDeadline? deadline, out bool budgetBound)
    {
        TimeSpan timeout = TimeSpan.FromMilliseconds(SplitTimeoutMilliseconds);
        budgetBound = false;
        if (deadline is not null && deadline.Remaining < timeout)
        {
            timeout = deadline.Remaining;
            budgetBound = true;
        }

        // A timeout must be positive: a budget that is gone is a timeout of
        // one millisecond, which a long message does not meet.
        if (timeout < TimeSpan.FromMilliseconds(1))
        {
            timeout = TimeSpan.FromMilliseconds(1);
        }

        return new Regex(ConventionalSplitPattern, RegexOptions.CultureInvariant, timeout);
    }

    // `splitMessages`: the messages of the commits a message carries: the
    // conventional commits of the message itself, then the messages of the
    // nested commits.
    //
    //   function splitMessages(message) {
    //       const parts = message.split('BEGIN_NESTED_COMMIT');
    //       const messages = [parts.shift()];
    //       for (const part of parts) {
    //           const [newMessage, ...rest] = part.split('END_NESTED_COMMIT');
    //           messages.push(newMessage);
    //           messages[0] = messages[0] + rest.join('END_NESTED_COMMIT');
    //       }
    //       const conventionalCommits = messages[0]
    //           .split(/\r?\n\r?\n(?=(?:feat|fix|docs|style|refactor|perf|test|build|ci|chore|revert)(?:\(.*?\))?: )/)
    //           .filter(Boolean);
    //       return [...conventionalCommits, ...messages.slice(1)];
    //   }
    public static List<string> SplitMessages(string message, ParseDeadline? deadline = null)
    {
        // `parts.shift()`: the first part is the message itself, the parts
        // that follow are the nested commits.
        string[] parts = message.Split(ReleasePleaseInput.BeginNestedCommit, StringSplitOptions.None);
        List<string> messages = [parts[0]];

        for (int i = 1; i < parts.Length; i++)
        {
            // `const [newMessage, ...rest] = part.split('END_NESTED_COMMIT')`:
            // the text before the first end marker is the message of the
            // nested commit, the text that follows it goes back to the
            // message of the commit.
            string[] nested = parts[i].Split(ReleasePleaseInput.EndNestedCommit, StringSplitOptions.None);
            messages.Add(nested[0]);
            messages[0] += string.Join(ReleasePleaseInput.EndNestedCommit, nested[1..]);
        }

        // A budget that is gone ends the parse before the split, so the answer
        // names the budget and not the timeout of the regular expression.
        deadline?.ThrowIfExpired();
        List<string> conventional = [];
        foreach (string part in SplitConventional(messages[0], deadline))
        {
            // `filter(Boolean)`: the empty parts are dropped.
            if (part.Length > 0)
            {
                conventional.Add(part);
            }
        }

        // `[...conventionalCommits, ...messages.slice(1)]`
        for (int i = 1; i < messages.Count; i++)
        {
            conventional.Add(messages[i]);
        }

        return conventional;
    }

    // The split of the message into its conventional commits. A timeout of
    // the regular expression that the budget of the parse shortened is the
    // budget's timeout, and says so; one at the cap of the split keeps the
    // message of the regular expression.
    private static string[] SplitConventional(string message, ParseDeadline? deadline)
    {
        Regex split = ConventionalSplitRegex(deadline, out bool budgetBound);
        try
        {
            return split.Split(message);
        }
        catch (RegexMatchTimeoutException) when (budgetBound && deadline is not null)
        {
            throw deadline.Expired();
        }
    }

    // `preprocessCommitMessage`: the message of the commit, or the override
    // the body of the pull request carries when it has one.
    //
    //   function preprocessCommitMessage(commit) {
    //       if (commit.pullRequest) {
    //           const overrideMessage = (commit.pullRequest.body.split('BEGIN_COMMIT_OVERRIDE')[1] || '')
    //               .split('END_COMMIT_OVERRIDE')[0]
    //               .trim();
    //           if (overrideMessage) {
    //               return overrideMessage;
    //           }
    //       }
    //       return commit.message;
    //   }
    public static string PreprocessCommitMessage(ReleasePleaseCommit commit)
    {
        if (commit.PullRequestBody is not null)
        {
            string[] overrideParts = commit.PullRequestBody.Split(ReleasePleaseInput.BeginCommitOverride, StringSplitOptions.None);
            string afterMarker = overrideParts.Length > 1 ? overrideParts[1] : string.Empty;
            string[] endParts = afterMarker.Split(ReleasePleaseInput.EndCommitOverride, StringSplitOptions.None);
            string overrideMessage = JsText.Trim(endParts[0]);

            if (overrideMessage.Length > 0)
            {
                return overrideMessage;
            }
        }

        return commit.Message;
    }

    // `parseCommits`: the commits of a message: the commits of the parse of
    // the message, filtered and post-processed.
    //
    //   function parseCommits(message) {
    //       return conventionalCommitsFilter(toConventionalChangelogFormat(parser.parser(message))).map(postProcessCommits);
    //   }
    public static List<ChangelogCommit> ParseCommits(string message, ParseDeadline? deadline = null)
    {
        List<ChangelogCommit> commits = ReleasePleaseConversion.ToConventionalChangelogFormat(CommitParser.Parse(message, deadline));
        List<ChangelogCommit> filtered = ConventionalCommitsFilter.Filter(commits);

        List<ChangelogCommit> parsed = [];
        foreach (ChangelogCommit commit in filtered)
        {
            parsed.Add(ReleasePleasePostProcess.PostProcessCommits(commit));
        }

        return parsed;
    }

    // `parseConventionalCommits`: the commits of a list of commits, and the
    // parts of their messages the parser could not read.
    //
    //   function parseConventionalCommits(commits, logger = logger_1.logger) {
    //       const conventionalCommits = [];
    //       for (const commit of commits) {
    //           for (const commitMessage of splitMessages(preprocessCommitMessage(commit))) {
    //               try {
    //                   for (const parsedCommit of parseCommits(commitMessage)) {
    //                       const breaking = parsedCommit.notes.filter(note => note.title === 'BREAKING CHANGE')
    //                           .length > 0;
    //                       conventionalCommits.push({ ... });
    //                   }
    //               }
    //               catch (_err) {
    //                   logger.debug(`commit could not be parsed: ${commit.sha} ${commit.message.split('\n')[0]}`);
    //                   logger.debug(`error message: ${_err}`);
    //               }
    //           }
    //       }
    //       return conventionalCommits;
    //   }
    //
    // The `try` wraps the whole loop over the commits of a part, so a part
    // that throws drops the commits it would have produced, and only them.
    public static ParseResult ParseConventionalCommits(
        IReadOnlyList<ReleasePleaseCommit> commits,
        ParseDeadline? deadline = null)
    {
        List<ConventionalCommit> conventional = [];
        List<ParseDrop> drops = [];

        foreach (ReleasePleaseCommit commit in commits)
        {
            foreach (string part in SplitMessages(PreprocessCommitMessage(commit), deadline))
            {
                try
                {
                    foreach (ChangelogCommit parsed in ParseCommits(part, deadline))
                    {
                        conventional.Add(new ConventionalCommit(
                            commit.Sha,
                            parsed.Header,
                            parsed.Type,
                            parsed.Scope,
                            parsed.Subject,
                            parsed.Notes,
                            parsed.References,
                            HasBreakingNote(parsed)));
                    }
                }
                catch (ConventionalCommitParseException error)
                {
                    drops.Add(new ParseDrop(commit.Sha, FirstLine(commit.Message), part, error.Message));
                }
            }
        }

        return new ParseResult(conventional, drops);
    }

    // `parsedCommit.notes.filter(note => note.title === 'BREAKING CHANGE').length > 0`:
    // the commit carries a note of that title.
    private static bool HasBreakingNote(ChangelogCommit commit)
    {
        foreach (ChangelogNote note in commit.Notes)
        {
            if (string.Equals(note.Title, "BREAKING CHANGE", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // `commit.message.split('\n')[0]`: the first line of the message.
    private static string FirstLine(string message)
    {
        int index = message.IndexOf('\n', StringComparison.Ordinal);
        return index < 0 ? message : message[..index];
    }
}
