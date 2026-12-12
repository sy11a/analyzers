using Sy11a.Gate;
using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GateSignalsRuleTestSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0106 and the catalog severities (0010 R-052, spec C-6): a default severity or a decision severity that the head raises
/// for a rule the base holds is a signal. Hidden ranks as silent, Info as suggestion; a base without a rank is raised by a
/// warning or an error and not by anything below.
/// </summary>
public sealed class GateSignalsCatalogSeverityTests
{
    private static readonly string[] _catalogPath = [Catalog];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The run over a change of the catalog alone, from baseCatalog to headCatalog.
    private static RunContext ContextOf(string title, string baseCatalog, string headCatalog)
        => Context(title, _catalogPath, Files(Catalog, baseCatalog, headCatalog));

    private static string DefaultOf(string? severity) => CatalogWith(("CA1", severity, null));

    private static string DecisionOf(string? severity) => CatalogWith(("CA1", "Hidden", severity));

    [Fact]
    public async Task A_default_severity_raised_from_Hidden_to_Warning_is_a_finding_that_says_soAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", DefaultOf("Hidden"), DefaultOf("Warning")), Token);

        Finding finding = Assert.Single(outcome.Findings);
        Assert.Contains("raises the default severity of CA1 from Hidden to Warning", finding.Message, StringComparison.Ordinal);
        Assert.Equal("gh pr edit 9 --title 'feat: x'", finding.Details!.FixCommand);
    }

    [Fact]
    public async Task A_decision_severity_raised_from_none_to_error_is_a_finding_that_says_soAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", DecisionOf("none"), DecisionOf("error")), Token);

        Assert.Contains("raises the decision of CA1 from none to error", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_default_and_a_decision_raised_together_are_two_signals_in_one_findingAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", CatalogWith(("CA1", "Hidden", "none")), CatalogWith(("CA1", "Warning", "error"))), Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("raises the default severity of CA1 from Hidden to Warning, raises the decision of CA1 from none to error", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Hidden", "Info", true)]
    [InlineData("Hidden", "Warning", true)]
    [InlineData("Info", "Warning", true)]
    [InlineData("Warning", "Error", true)]
    [InlineData("HIDDEN", "info", true)]
    [InlineData("refactoring", "Info", true)]
    [InlineData("Info", "Hidden", false)]
    [InlineData("Error", "Warning", false)]
    [InlineData("Warning", "Hidden", false)]
    [InlineData("Hidden", "Hidden", false)]
    [InlineData("Info", "Info", false)]
    [InlineData("Warning", "warning", false)]
    [InlineData("Hidden", "silent", false)]
    [InlineData("silent", "Hidden", false)]
    [InlineData("Info", "suggestion", false)]
    [InlineData("suggestion", "Info", false)]
    [InlineData("Hidden", "Default", false)]
    [InlineData("Hidden", "bogus", false)]
    public async Task A_default_severity_is_a_signal_only_when_the_head_ranks_above_the_baseAsync(string was, string now, bool signal)
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", DefaultOf(was), DefaultOf(now)), Token);

        Assert.Equal(signal ? 1 : 0, outcome.Findings.Count);
        Assert.Null(outcome.Problem);
    }

    [Theory]
    [InlineData("none", "error", true)]
    [InlineData("none", "warning", true)]
    [InlineData("suggestion", "warning", true)]
    [InlineData("silent", "suggestion", true)]
    [InlineData("error", "warning", false)]
    [InlineData("error", "none", false)]
    [InlineData("error", "error", false)]
    [InlineData("none", "none", false)]
    public async Task A_decision_severity_is_a_signal_only_when_the_head_ranks_above_the_baseAsync(string was, string now, bool signal)
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", DecisionOf(was), DecisionOf(now)), Token);

        Assert.Equal(signal ? 1 : 0, outcome.Findings.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Default")]
    [InlineData("bogus")]
    public async Task A_base_without_a_rank_raised_to_warning_or_error_is_a_raiseAsync(string? was)
    {
        RuleOutcome warning = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", DefaultOf(was), DefaultOf("Warning")), Token);
        RuleOutcome error = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", DefaultOf(was), DefaultOf("Error")), Token);

        Assert.Contains("raises the default severity of CA1 to Warning", Assert.Single(warning.Findings).Message, StringComparison.Ordinal);
        Assert.Contains("raises the default severity of CA1 to Error", Assert.Single(error.Findings).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Default")]
    [InlineData("bogus")]
    public async Task A_base_without_a_rank_moved_to_suggestion_or_below_is_cleanAsync(string? was)
    {
        foreach (string now in new[] { "Info", "Hidden", "suggestion", "silent", "none" })
        {
            RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", DefaultOf(was), DefaultOf(now)), Token);

            Assert.Empty(outcome.Findings);
        }
    }

    [Fact]
    public async Task A_head_without_a_rank_is_no_signal_whatever_the_base_wasAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", DefaultOf("Hidden"), DefaultOf(severity: null)), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_decision_the_catalog_does_not_carry_at_all_is_no_signalAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", CatalogOf("CA1"), CatalogOf("CA1")), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_new_id_still_adds_and_its_own_severity_is_not_also_a_raiseAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", CatalogWith(("CA1", "Hidden", "none")), CatalogWith(("CA1", "Hidden", "none"), ("CA2", "Error", "error"))), Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("adds CA2", message, StringComparison.Ordinal);
        Assert.DoesNotContain("raises", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_raise_next_to_an_added_id_names_both_in_the_order_added_firstAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", CatalogWith(("CA1", "Hidden", null)), CatalogWith(("CA1", "Warning", null), ("CA2", "Hidden", null))), Token);

        Assert.Contains("adds CA2, raises the default severity of CA1 from Hidden to Warning", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_raise_typed_feat_is_cleanAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf("feat: x", DefaultOf("Hidden"), DefaultOf("Error")), Token);

        Assert.Empty(outcome.Findings);
    }

    [Fact]
    public async Task A_rule_that_leaves_the_catalog_is_no_signalAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf("fix: x", CatalogWith(("CA1", "Hidden", "none"), ("CA2", "Hidden", "none")), CatalogWith(("CA1", "Hidden", "none"))), Token);

        Assert.Empty(outcome.Findings);
    }
}
