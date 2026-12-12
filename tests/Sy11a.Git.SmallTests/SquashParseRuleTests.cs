using System.Globalization;
using Sy11a.Gate;
using Sy11a.Git.Inputs;
using Sy11a.Git.Rules;
using Sy11a.Git.SmallTests.ReleasePlease;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0103, the squash message release-please cannot parse (0010 R-040, S-1): where the finding sits, what it says, and that
/// it fires on #606, #561 and #439 and on no other message of this repository's history.
/// </summary>
public sealed class SquashParseRuleTests
{
    private const string S1Body = "First line of the body.\nSecond line.\n`Sy11a.Lint( is quoted without its closing parenthesis\nLast line.\n";

    private static readonly string[] _realBodies = ["#606", "#561", "#439"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The run over the pull request's title and body, before the pull request is created.
    private static RunContext ContextOf(string title, string body, bool releasePlease = true, int? number = null)
    {
        PullRequestText text = new(number, title, body, "master", "feature/x", "OPEN");
        GitChange change = new("feature/x", "origin/master", "base", "head", [], [], text);
        return PreCreateContext.For(change) with { ReleasePlease = releasePlease };
    }

    private static (string Title, string Body) Split(string message)
    {
        int blank = message.IndexOf("\n\n", StringComparison.Ordinal);
        return blank < 0
            ? (message, string.Empty)
            : (message[..blank], message[(blank + 2)..]);
    }

    private static int OracleLine(CorpusEntry entry)
    {
        string error = entry.Expected["logged"]!.AsArray()
            .Select(static node => node!.GetValue<string>())
            .Single(static line => line.Contains("error message: Error: ", StringComparison.Ordinal));
        int at = error.LastIndexOf(" at ", StringComparison.Ordinal);
        string position = error[(at + 4)..];
        return int.Parse(position[..position.IndexOf(':', StringComparison.Ordinal)], CultureInfo.InvariantCulture);
    }

    [Fact]
    public void The_rule_is_registered_as_SYG0103()
    {
        IGitRule rule = Assert.Single(RuleInfoTable.All, static candidate => candidate.Info.Id is "SYG0103");

        Assert.Equal<string>(["SYG0101", "SYG0102", "SYG0103", "SYG0104", "SYG0105", "SYG0106", "SYG0107", "SYG0108", "SYG0109", "SYG0110", "SYG0111", "SYG0112", "SYG0113", "SYG0114", "SYG0115", "SYG0116"], RuleInfoTable.Infos.Select(static info => info.Id), StringComparer.Ordinal);
        Assert.Equal(RuleInputs.PullRequestText, rule.Needs);
        Assert.Contains("#606", rule.Info.Why, StringComparison.Ordinal);
        Assert.Contains("#561", rule.Info.Why, StringComparison.Ordinal);
        Assert.Contains("#439", rule.Info.Why, StringComparison.Ordinal);
    }

    [Fact]
    public async Task S1_a_body_line_that_opens_a_parenthesis_it_does_not_close_is_one_finding_on_that_lineAsync()
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: x", S1Body), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0103", finding.RuleId);
        Assert.Equal("error", finding.Level);
        Assert.NotNull(finding.Details);
        Assert.Equal("body", finding.Details.Subject);
        Assert.Equal(3, finding.StartLine);
        Assert.Equal("safe", finding.Details.FixSafety);
        Assert.Contains("`Sy11a.Lint( is quoted without its closing parenthesis", finding.Message, StringComparison.Ordinal);
        Assert.Empty(outcome.Advisory);
        Assert.Null(outcome.GitHubUnavailable);
    }

    [Fact]
    public async Task A_body_that_parses_gives_no_findingAsync()
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: x", "First line.\n`Sy11a.Lint()` is quoted.\n"), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task Without_release_please_the_s1_body_gives_no_findingAsync()
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: x", S1Body, releasePlease: false), Token);

        Assert.Empty(outcome.Findings);
        Assert.Empty(outcome.Advisory);
    }

    [Fact]
    public async Task A_title_that_is_not_conventional_is_a_finding_on_the_titleAsync()
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("Wire cost-guard in blocking mode (#21)", "Fine body.\n"), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("title", finding.Details!.Subject);
        Assert.Equal(1, finding.StartLine);
        Assert.Contains("Wire cost-guard in blocking mode (#21)", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_override_moves_the_finding_to_the_bad_line_of_the_overrideAsync()
    {
        const string body = "Description of the change.\n\nBEGIN_COMMIT_OVERRIDE\nfix: x\n\nfine line\nbad( line\nEND_COMMIT_OVERRIDE\n";

        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: y", body), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("body", finding.Details!.Subject);
        Assert.Equal(7, finding.StartLine);
        Assert.Contains("bad( line", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_override_that_starts_after_blank_lines_reports_the_body_line_of_the_bad_lineAsync()
    {
        const string body = "Description.\n\nBEGIN_COMMIT_OVERRIDE\n\n\nfix: x\n\nbad( line\nEND_COMMIT_OVERRIDE\n";

        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: y", body), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("body", finding.Details!.Subject);
        Assert.Equal(8, finding.StartLine);
        Assert.Contains("bad( line", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_title_finding_advises_a_title_edit_and_not_a_body_editAsync()
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("Wire cost-guard in blocking mode (#21)", "Fine body.\n", number: 9), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr edit 9 --title '<title>'", finding.Details!.FixCommand);
        Assert.Equal("needs-operator", finding.Details.FixSafety);
        Assert.Contains("rewrite the title as `type(scope): subject`", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("body line", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_body_finding_keeps_the_body_edit_commandAsync()
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: x", S1Body, number: 9), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("gh pr edit 9 --body-file <file>", finding.Details!.FixCommand);
        Assert.Equal("safe", finding.Details.FixSafety);
    }

    [Fact]
    public async Task A_bad_line_in_a_nested_commit_is_reported_on_that_line_and_not_on_the_markerAsync()
    {
        const string body = "intro\n\nBEGIN_NESTED_COMMIT\nfix(a: b\nEND_NESTED_COMMIT\n";

        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: y", body), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("body", finding.Details!.Subject);
        Assert.Equal(4, finding.StartLine);
        Assert.Contains("fix(a: b", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lone_carriage_return_is_a_line_break_in_the_quoted_lineAsync()
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: y", "First.\rbad( line\rLast.\r"), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal(2, finding.StartLine);
        Assert.Contains("\"bad( line\"", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_carriage_return_line_feed_is_one_line_break_in_the_quoted_lineAsync()
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: y", "First.\r\nbad( line\r\nLast.\r\n"), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal(2, finding.StartLine);
        Assert.Contains("\"bad( line\"", finding.Message, StringComparison.Ordinal);
    }

    private static string PlainBody(int lines)
        => string.Join('\n', Enumerable.Range(1, lines).Select(static n => "line " + n.ToString(CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData(1000)]
    [InlineData(4999)]
    [InlineData(5000)]
    public async Task A_plain_body_up_to_the_depth_bound_gives_no_findingAsync(int lines)
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: x", PlainBody(lines)), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Theory]
    [InlineData(5001)]
    [InlineData(10000)]
    public async Task A_plain_body_deeper_than_the_bound_is_one_findingAsync(int lines)
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: x", PlainBody(lines)), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0103", finding.RuleId);
        Assert.Null(outcome.Problem);
    }

    [Theory]
    [InlineData(5001)]
    [InlineData(10000)]
    public async Task The_finding_of_a_body_deeper_than_the_bound_names_the_stack_limitAsync(int lines)
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: x", PlainBody(lines)), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Contains("may run out of stack", finding.Message, StringComparison.Ordinal);
        Assert.Contains("the gate stops at 5000 body lines", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_thread_with_too_little_stack_is_a_problem_of_the_tool_and_not_a_findingAsync()
    {
        Task<RuleOutcome>? started = null;
        Thread thread = new(
            () => started = new SquashParseRule().CheckAsync(ContextOf("fix: x", PlainBody(4000)), Token),
            maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();

        RuleOutcome outcome = await started!;

        Assert.Empty(outcome.Findings);
        Assert.NotNull(outcome.Problem);
        Assert.Contains("ran out of stack", outcome.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_split_regex_that_times_out_is_a_problem_of_the_run_and_not_a_findingAsync()
    {
        // Scopes that open and never close, up to just under the size bound:
        // the lazy scope of the split regular expression has work on each one,
        // far more than the one millisecond the budget leaves.
        string scope = "\n\nfix(" + new string('a', 4000);
        string body = string.Concat(Enumerable.Repeat(scope, (SquashParseRule.MaxMessageLength - 64) / scope.Length));

        RuleOutcome outcome = await new SquashParseRule(TimeSpan.FromMilliseconds(1)).CheckAsync(ContextOf("fix: x", body), Token);

        Assert.Empty(outcome.Findings);
        Assert.NotNull(outcome.Problem);
        Assert.Equal("SYG-PARSE", outcome.Problem.Id);
        Assert.Contains("did not finish in time", outcome.Problem.Message, StringComparison.Ordinal);
        // #1245 (S2): the budget shortened the split's timeout, so the timeout is the budget's and names it; before the
        // fix the regex's own "Regex engine has timed out" message won the race on practically every run (the flake).
        Assert.Contains("the parse used up its time budget of 0.001 s", outcome.Problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Regex", outcome.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_parse_that_uses_up_its_time_budget_is_a_problem_of_the_run_and_not_a_findingAsync()
    {
        RuleOutcome outcome = await new SquashParseRule(TimeSpan.Zero).CheckAsync(ContextOf("fix: x", "a body line\nanother line\n"), Token);

        Assert.Empty(outcome.Findings);
        Assert.NotNull(outcome.Problem);
        Assert.Equal("SYG-PARSE", outcome.Problem.Id);
        Assert.Contains("did not finish in time", outcome.Problem.Message, StringComparison.Ordinal);
        Assert.Contains("time budget", outcome.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_squash_message_over_the_size_bound_is_a_problem_of_the_run_and_not_a_findingAsync()
    {
        string body = new('a', SquashParseRule.MaxMessageLength);

        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: x", body), Token);

        Assert.Empty(outcome.Findings);
        Assert.NotNull(outcome.Problem);
        Assert.Equal("SYG-PARSE", outcome.Problem.Id);
        Assert.Contains("the gate parses at most 1048576", outcome.Problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_squash_message_of_exactly_the_size_bound_is_parsedAsync()
    {
        // "fix: x" + a blank line + the body fill the bound to the character.
        string body = new('a', SquashParseRule.MaxMessageLength - "fix: x\n\n".Length);

        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: x", body), Token);

        Assert.Empty(outcome.Findings);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task An_override_that_parses_hides_a_bad_line_of_the_bodyAsync()
    {
        const string body = "bad( line\n\nBEGIN_COMMIT_OVERRIDE\nfix: x\nEND_COMMIT_OVERRIDE\n";

        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: y", body), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task The_fix_command_names_the_pull_request_when_it_has_a_numberAsync()
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: x", S1Body, number: 742), Token);

        Assert.Equal("gh pr edit 742 --body-file <file>", Assert.Single(outcome.Findings).Details!.FixCommand);
    }

    [Fact]
    public async Task The_fix_command_is_a_planned_text_when_there_is_no_pull_requestAsync()
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: x", S1Body, number: null), Token);

        Assert.Equal("edit the --body-file text, then pass it again", Assert.Single(outcome.Findings).Details!.FixCommand);
        Assert.False(Assert.Single(outcome.Findings).Details!.FixSharedRef);
    }

    [Fact]
    public async Task The_finding_carries_the_do_text_and_the_rule_pathAsync()
    {
        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf("fix: x", S1Body), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Contains(new SquashParseRule().Info.Do!, finding.Message, StringComparison.Ordinal);
        Assert.Equal(string.Empty, finding.Path);
    }

    [Theory]
    [InlineData("#606")]
    [InlineData("#561")]
    [InlineData("#439")]
    public async Task The_real_squash_messages_of_the_silent_drops_fire_on_the_line_the_parser_failed_atAsync(string pullRequest)
    {
        CorpusEntry entry = OracleCorpus.Read("history.jsonl").Entries
            .Single(e => e.Message.Split('\n')[0].EndsWith("(" + pullRequest + ")", StringComparison.Ordinal));
        (string title, string body) = Split(entry.Message);

        RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf(title, body), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Equal("SYG0103", finding.RuleId);
        Assert.Equal("body", finding.Details!.Subject);
        Assert.Equal(OracleLine(entry) - 2, finding.StartLine);
        string failing = body.Split('\n')[finding.StartLine - 1].Trim();
        Assert.Contains(failing, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_history_fires_exactly_where_the_oracle_dropped_and_on_the_expected_subjectAsync()
    {
        CorpusFile history = OracleCorpus.Read("history.jsonl");
        List<string> mismatches = [];
        int dropped = 0;

        foreach (CorpusEntry entry in history.Entries)
        {
            (string title, string body) = Split(entry.Message);
            RuleOutcome outcome = await new SquashParseRule().CheckAsync(ContextOf(title, body), Token);
            bool expectedDrop = entry.Expected["dropped"]!.GetValue<bool>();

            if (!expectedDrop)
            {
                if (outcome.Findings.Count is not 0)
                {
                    mismatches.Add(entry.Id + ": expected no finding, got " + outcome.Findings[0].Message);
                }

                continue;
            }

            dropped++;
            if (outcome.Findings.Count is not 1)
            {
                mismatches.Add(entry.Id + ": expected one finding, got " + outcome.Findings.Count.ToString(CultureInfo.InvariantCulture));
                continue;
            }

            Finding finding = outcome.Findings[0];
            int oracleLine = OracleLine(entry);
            string subject = _realBodies.Any(number => entry.Message.Split('\n')[0].EndsWith("(" + number + ")", StringComparison.Ordinal))
                ? "body"
                : "title";
            int line = subject is "body" ? oracleLine - 2 : 1;
            if (finding.Details!.Subject != subject || finding.StartLine != line)
            {
                mismatches.Add(string.Create(CultureInfo.InvariantCulture, $"{entry.Id}: expected {subject} line {line}, got {finding.Details.Subject} line {finding.StartLine}"));
            }
        }

        Assert.Equal(7, dropped);
        Assert.True(mismatches.Count is 0, string.Join('\n', mismatches));
    }
}
