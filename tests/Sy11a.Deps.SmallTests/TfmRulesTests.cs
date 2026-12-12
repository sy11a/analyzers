using Sy11a.Deps.Rules;

namespace Sy11a.Deps.SmallTests;

/// <summary>
/// SYV0022 (0011 R-062): a project that targets a channel past its end-of-support date is an error finding, one within 90 days
/// is an advisory finding with the days left, a channel the release index does not list is not checked, and each verdict
/// is once per project and channel. Pure: inputs in memory, today an argument.
/// </summary>
public sealed class TfmRulesTests
{
    private static readonly DateOnly _today = new(2026, 10, 25);

    private static TfmInput Input(string project, string moniker, string file = "", int line = 3)
        => new(project, moniker, file.Length is 0 ? project : file, line);

    private static HostChannel Channel(string channel, DateOnly? endOfSupport)
        => new(channel, endOfSupport, []);

    private static Dictionary<string, HostChannel> Channels(params HostChannel[] channels)
        => channels.ToDictionary(c => c.Channel, StringComparer.Ordinal);

    private static TfmVerdict Evaluate(IReadOnlyList<TfmInput> inputs, Dictionary<string, HostChannel> channels, DateOnly? today = null)
        => TfmRules.Evaluate(inputs, channels, today ?? _today);

    private static TfmFinding Single(TfmVerdict verdict)
    {
        Assert.Empty(verdict.NotChecked);
        return Assert.Single(verdict.Findings);
    }

    // ---- the windows

    [Fact]
    public void The_rule_id_is_SYV0022() =>
        Assert.Equal("SYV0022", TfmRules.EndOfSupportId);

    [Fact]
    public void A_channel_past_its_date_is_an_error_with_the_exact_message_at_the_place_the_value_is_written()
    {
        TfmVerdict verdict = Evaluate(
            [Input("src/a/a.csproj", "net9.0", file: "Directory.Build.props", line: 7)],
            Channels(Channel("9.0", new DateOnly(2026, 10, 1))));

        TfmFinding finding = Single(verdict);

        Assert.Equal(new TfmFinding(
            "SYV0022",
            IsError: true,
            "Directory.Build.props",
            7,
            "src/a/a.csproj targets net9.0: channel 9.0 reached end of support on 2026-10-01",
            ProjectPath: "src/a/a.csproj",
            Channel: "9.0"), finding);
    }

    [Fact]
    public void On_the_end_of_support_date_itself_the_channel_is_already_past()
    {
        TfmFinding finding = Single(Evaluate([Input("a.csproj", "net9.0")], Channels(Channel("9.0", _today))));

        Assert.True(finding.IsError);
        Assert.EndsWith("reached end of support on 2026-10-25", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_day_before_the_date_is_an_advisory_with_one_day_left()
    {
        TfmFinding finding = Single(Evaluate([Input("a.csproj", "net9.0")], Channels(Channel("9.0", _today.AddDays(1)))));

        Assert.False(finding.IsError);
        Assert.Equal("a.csproj targets net9.0: channel 9.0 reaches end of support on 2026-10-26, 1 days left", finding.Message);
    }

    [Fact]
    public void Exactly_90_days_before_the_date_is_still_an_advisory()
    {
        TfmFinding finding = Single(Evaluate([Input("a.csproj", "net9.0")], Channels(Channel("9.0", _today.AddDays(90)))));

        Assert.False(finding.IsError);
        Assert.EndsWith(", 90 days left", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Further_than_90_days_from_the_date_is_silent()
    {
        TfmVerdict verdict = Evaluate([Input("a.csproj", "net10.0")], Channels(Channel("10.0", _today.AddDays(91))));

        Assert.Empty(verdict.Findings);
        Assert.Empty(verdict.NotChecked);
    }

    [Fact]
    public void A_channel_with_no_date_in_the_mirror_is_silent()
    {
        TfmVerdict verdict = Evaluate([Input("a.csproj", "net10.0")], Channels(Channel("10.0", endOfSupport: null)));

        Assert.Empty(verdict.Findings);
        Assert.Empty(verdict.NotChecked);
    }

    [Fact]
    public void A_platform_suffix_does_not_change_the_channel_and_the_message_quotes_the_moniker_as_written()
    {
        TfmFinding finding = Single(Evaluate(
            [Input("a.csproj", "net8.0-windows")],
            Channels(Channel("8.0", new DateOnly(2026, 11, 10))),
            today: new DateOnly(2026, 11, 10)));

        Assert.Equal("a.csproj targets net8.0-windows: channel 8.0 reached end of support on 2026-11-10", finding.Message);
    }

    // ---- not checked

    [Fact]
    public void A_channel_the_index_does_not_list_is_not_checked_with_the_reason()
    {
        TfmVerdict verdict = Evaluate([Input("src/a/a.csproj", "net8.0")], Channels(Channel("10.0", new DateOnly(2028, 11, 14))));

        Assert.Empty(verdict.Findings);
        Assert.Equal(
            ["src/a/a.csproj: net8.0: channel 8.0 is not in the mirror's release index (the mirror may be older than the framework)"],
            verdict.NotChecked);
    }

    [Fact]
    public void A_moniker_the_gate_does_not_know_is_not_checked_by_name()
    {
        TfmVerdict verdict = Evaluate([Input("a.csproj", "foo1.0")], Channels());

        Assert.Empty(verdict.Findings);
        Assert.Equal(["a.csproj: foo1.0: not a target framework the gate knows"], verdict.NotChecked);
    }

    [Theory]
    [InlineData("netstandard2.0")]
    [InlineData("net48")]
    public void A_world_the_gate_does_not_date_makes_neither_a_finding_nor_a_line(string moniker)
    {
        TfmVerdict verdict = Evaluate([Input("a.csproj", moniker)], Channels());

        Assert.Empty(verdict.Findings);
        Assert.Empty(verdict.NotChecked);
    }

    // ---- once per project and channel

    [Fact]
    public void Two_monikers_of_one_channel_in_one_project_answer_once_at_the_first()
    {
        TfmVerdict verdict = Evaluate(
            [Input("a.csproj", "net9.0", line: 3), Input("a.csproj", "net9.0-windows", line: 4)],
            Channels(Channel("9.0", new DateOnly(2026, 10, 1))));

        TfmFinding finding = Single(verdict);

        Assert.Equal(3, finding.Line);
        Assert.Contains("targets net9.0:", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_multi_targeted_project_has_one_verdict_per_channel_it_targets()
    {
        TfmVerdict verdict = Evaluate(
            [Input("a.csproj", "net10.0"), Input("a.csproj", "net9.0"), Input("a.csproj", "net8.0")],
            Channels(Channel("10.0", new DateOnly(2028, 11, 14)), Channel("9.0", new DateOnly(2026, 10, 1)), Channel("8.0", new DateOnly(2026, 10, 1))));

        Assert.Equal(
            [
                "a.csproj targets net9.0: channel 9.0 reached end of support on 2026-10-01",
                "a.csproj targets net8.0: channel 8.0 reached end of support on 2026-10-01",
            ],
            verdict.Findings.Select(f => f.Message),
            StringComparer.Ordinal);
    }

    [Fact]
    public void The_same_channel_in_two_projects_is_two_findings()
    {
        TfmVerdict verdict = Evaluate(
            [Input("a/a.csproj", "net9.0"), Input("b/b.csproj", "net9.0")],
            Channels(Channel("9.0", new DateOnly(2026, 10, 1))));

        Assert.Equal(2, verdict.Findings.Count);
    }

    [Fact]
    public void A_missing_channel_is_one_line_per_project_however_many_monikers_name_it()
    {
        TfmVerdict verdict = Evaluate(
            [Input("a.csproj", "net8.0"), Input("a.csproj", "net8.0-windows"), Input("b.csproj", "net8.0")],
            Channels());

        Assert.Equal(2, verdict.NotChecked.Count);
        Assert.StartsWith("a.csproj: net8.0:", verdict.NotChecked[0], StringComparison.Ordinal);
        Assert.StartsWith("b.csproj: net8.0:", verdict.NotChecked[1], StringComparison.Ordinal);
    }

    [Fact]
    public void The_findings_are_in_the_input_order()
    {
        TfmVerdict verdict = Evaluate(
            [Input("z.csproj", "net9.0"), Input("a.csproj", "net9.0")],
            Channels(Channel("9.0", new DateOnly(2026, 10, 1))));

        Assert.StartsWith("z.csproj", verdict.Findings[0].Message, StringComparison.Ordinal);
        Assert.StartsWith("a.csproj", verdict.Findings[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_error_and_an_advisory_and_a_missing_channel_come_out_of_one_evaluation()
    {
        TfmVerdict verdict = Evaluate(
            [Input("a.csproj", "net8.0"), Input("a.csproj", "net9.0"), Input("a.csproj", "net6.0")],
            Channels(Channel("8.0", new DateOnly(2026, 10, 1)), Channel("9.0", _today.AddDays(16))));

        Assert.Equal([true, false], verdict.Findings.Select(f => f.IsError));
        _ = Assert.Single(verdict.NotChecked);
    }

    [Fact]
    public void An_empty_input_is_an_empty_verdict()
    {
        TfmVerdict verdict = Evaluate([], Channels());

        Assert.Empty(verdict.Findings);
        Assert.Empty(verdict.NotChecked);
    }

    // ---- the channels the caller loads

    [Fact]
    public void ChannelsOf_lists_each_targeted_channel_once_in_first_seen_order()
    {
        IReadOnlyList<string> channels = TfmRules.ChannelsOf(
        [
            Input("a.csproj", "net9.0"),
            Input("b.csproj", "net8.0-windows"),
            Input("c.csproj", "net9.0"),
            Input("d.csproj", "netcoreapp3.1"),
        ]);

        Assert.Equal(["9.0", "8.0", "3.1"], channels);
    }

    [Fact]
    public void ChannelsOf_skips_the_worlds_without_a_channel_and_the_monikers_it_does_not_know()
    {
        IReadOnlyList<string> channels = TfmRules.ChannelsOf(
            [Input("a.csproj", "netstandard2.0"), Input("a.csproj", "net48"), Input("a.csproj", "foo"), Input("a.csproj", "net10.0")]);

        Assert.Equal(["10.0"], channels);
    }

    // ---- the illegal monikers (d09n, review 1.4 item 6)

    [Fact]
    public void An_illegal_moniker_is_one_problem_naming_the_project_the_moniker_and_the_place()
    {
        IReadOnlyList<string> problems = TfmRules.IllegalMonikerProblems(
            [Input("a.csproj", "net10.0"), Input("b.csproj", "net11", file: "Directory.Build.props", line: 7), Input("c.csproj", "netstandard2.0")]);

        Assert.Equal(["b.csproj: 'net11' at Directory.Build.props:7 is not a legal target framework moniker"], problems);
    }

    [Fact]
    public void Illegal_monikers_are_capped_at_100_and_one_closing_line_counts_the_rest()
    {
        TfmInput[] inputs = [.. Enumerable.Range(0, 150).Select(i => Input("p" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".csproj", "net11"))];

        IReadOnlyList<string> problems = TfmRules.IllegalMonikerProblems(inputs);

        Assert.Equal(101, problems.Count);
        Assert.Equal("and 50 more illegal monikers", problems[100]);
    }

    [Fact]
    public void Exactly_100_illegal_monikers_have_no_closing_line()
    {
        TfmInput[] inputs = [.. Enumerable.Range(0, 100).Select(i => Input("p" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".csproj", "net11"))];

        Assert.Equal(100, TfmRules.IllegalMonikerProblems(inputs).Count);
    }
}
