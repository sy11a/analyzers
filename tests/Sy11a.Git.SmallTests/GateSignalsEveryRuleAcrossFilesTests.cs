using Sy11a.Git.Rules;
using static Sy11a.Git.SmallTests.GateSignalsRuleTestSupport;

namespace Sy11a.Git.SmallTests;

/// <summary>
/// SYG0106 reads the severity the head gives every rule over all the configured globalconfigs. The gate fails closed: an <c>error</c> in any file wins whatever the order,
/// and without one the dropped <c>warning</c> key is clean (0010 R-052, #757). There is no "last value" any more: an error in any globalconfig counts.
/// The key is read as well in a globalconfig the base configured and the head settings drop but keep in the tree, and each head globalconfig is read once (#780).
/// </summary>
public sealed class GateSignalsEveryRuleAcrossFilesTests
{
    private const string FileA = "policy/a.globalconfig";

    private const string FileB = "policy/b.globalconfig";

    private const string DroppedWarning = "dotnet_diagnostic.CA1234.severity = warning\n";

    private const string AfterDrop = "is_global = true\n";

    private static readonly string[] _onlyA = [FileA];

    private static readonly string[] _both = [FileA, FileB];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Every(string severity) => "dotnet_analyzer_diagnostic.severity = " + severity + "\n";

    // File A drops its warning key. File B is configured too and holds the every-rule key, the same at the base and at the head.
    private static RunContext ContextOf(
        string aHead,
        string? bText,
        string aEvery = "",
        string[]? order = null,
        bool bChanged = false,
        string? bBase = null)
    {
        Dictionary<string, string> files = Files(FileA, DroppedWarning + aEvery, aHead + aEvery);
        string[] changed = _onlyA;
        if (bText is not null)
        {
            _ = With(files, HeadSha, FileB, bText);
            if (bChanged)
            {
                _ = With(files, BaseSha, FileB, bBase ?? bText);
                changed = _both;
            }
        }

        return Context(
            "fix: x",
            changed,
            files,
            SignalSettings(globalConfigs: order ?? _both),
            headFiles: [Catalog, FileA, FileB],
            baseFiles: [Catalog, FileA, FileB]);
    }

    // A catalog and a rule-kinds file, both changed between the base and the head.
    private static Dictionary<string, string> CatalogAndRuleKindsFiles()
    {
        Dictionary<string, string> files = Files(Catalog, CatalogOf("CA1"), CatalogOf("CA1", "CA2"));
        _ = With(files, BaseSha, RuleKindsPath, RuleKindsOf(("CA1", "warn")));
        return With(files, HeadSha, RuleKindsPath, RuleKindsOf(("CA1", "block")));
    }

    [Fact]
    public async Task A_change_touching_a_catalog_rule_kinds_and_two_globalconfigs_reads_each_revision_and_path_at_most_onceAsync()
    {
        // File A drops its warning (compared base to head); file B holds the every-rule key and is changed too, so it is both compared and needed by the every-rule check.
        // The catalog is also a configured globalconfig, so the every-rule check and the catalog comparison both want its head text: it is read once (#801).
        Dictionary<string, string> files = CatalogAndRuleKindsFiles();
        _ = With(files, BaseSha, FileA, DroppedWarning);
        _ = With(files, HeadSha, FileA, AfterDrop);
        _ = With(files, BaseSha, FileB, Every("warning"));
        _ = With(files, HeadSha, FileB, Every("error"));
        RunContext context = Context(
            "fix: x",
            [Catalog, RuleKindsPath, FileA, FileB],
            files,
            SignalSettings(globalConfigs: [FileA, FileB, Catalog], ruleKinds: RuleKindsPath),
            headFiles: [Catalog, FileA, FileB, RuleKindsPath],
            baseFiles: [Catalog, FileA, FileB, RuleKindsPath]);

        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(context, Token);

        Assert.Null(outcome.Problem);
        Assert.NotEmpty(outcome.Findings);
        List<string> reads = [.. ((FakeGitReader)context.Git!).Reads.Where(static read => read.StartsWith("read:", StringComparison.Ordinal))];
        Assert.NotEmpty(reads);
        Assert.Equal(reads.Count, reads.Distinct(StringComparer.Ordinal).Count());
        _ = Assert.Single(reads, read => string.Equals(read, "read:" + HeadSha + ":" + Catalog, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_configured_path_missing_at_the_head_is_named_catalog_before_globalconfig_before_rule_kindsAsync()
    {
        // The three lists are checked in one loop, in the order catalog, globalconfig, rule kinds: the first missing path is the one named.
        Dictionary<string, string> files = Files(FileA, DroppedWarning, AfterDrop);
        RunContext all = Context("fix: x", _onlyA, files, SignalSettings(globalConfigs: _onlyA, ruleKinds: RuleKindsPath), headFiles: []);
        RunContext noKinds = Context("fix: x", _onlyA, files, SignalSettings(globalConfigs: _onlyA, ruleKinds: RuleKindsPath), headFiles: [Catalog, FileA]);
        RunContext noGlobal = Context("fix: x", _onlyA, files, SignalSettings(globalConfigs: _onlyA, ruleKinds: RuleKindsPath), headFiles: [Catalog, RuleKindsPath]);

        Assert.Contains("'" + Catalog + "' is not a file at the head revision", (await new GateSignalsRule().CheckAsync(all, Token)).Problem!.Message, StringComparison.Ordinal);
        Assert.Contains("'" + FileA + "' is not a file at the head revision", (await new GateSignalsRule().CheckAsync(noGlobal, Token)).Problem!.Message, StringComparison.Ordinal);
        Assert.Contains("'" + RuleKindsPath + "' is not a file at the head revision", (await new GateSignalsRule().CheckAsync(noKinds, Token)).Problem!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_global_error_in_another_configured_file_makes_the_dropped_warning_a_findingAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf(AfterDrop, Every("error")), Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("drops the warning setting of CA1234 under error", message, StringComparison.Ordinal);
        Assert.Null(outcome.Problem);
    }

    [Fact]
    public async Task A_global_warning_in_another_configured_file_leaves_the_dropped_warning_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(ContextOf(AfterDrop, Every("warning")), Token)).Findings);

    [Fact]
    public async Task No_global_key_in_any_configured_file_leaves_the_dropped_warning_cleanAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(ContextOf(AfterDrop, "dotnet_diagnostic.CA9.severity = error\n"), Token)).Findings);

    [Fact]
    public async Task A_configured_file_that_is_gone_at_the_head_says_nothingAsync()
        => Assert.Empty((await new GateSignalsRule().CheckAsync(ContextOf(AfterDrop, bText: null), Token)).Findings);

    [Fact]
    public async Task A_global_error_added_in_the_other_file_in_the_same_change_counts_and_is_named_as_a_raiseAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf(AfterDrop, Every("error"), bChanged: true, bBase: "is_global = true\n"), Token);

        string message = Assert.Single(outcome.Findings).Message;
        Assert.Contains("drops the warning setting of CA1234 under error", message, StringComparison.Ordinal);
        Assert.Contains("raises dotnet_analyzer_diagnostic.severity to error", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_error_in_any_file_wins_regardless_of_orderAsync()
    {
        // A says error, B (later) says warning: the error still wins, the gate fails closed.
        RuleOutcome inOrder = await new GateSignalsRule().CheckAsync(ContextOf(AfterDrop, Every("warning"), Every("error")), Token);
        Assert.Contains("under error", Assert.Single(inOrder.Findings).Message, StringComparison.Ordinal);

        // The same two files in the other order.
        RuleOutcome reversed = await new GateSignalsRule().CheckAsync(ContextOf(AfterDrop, Every("warning"), Every("error"), order: [FileB, FileA]), Token);
        Assert.Contains("under error", Assert.Single(reversed.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_an_error_in_any_file_a_dropped_warning_is_cleanAsync()
    {
        // Neither file says error, so neither order reaches an error: the dropped warning stays clean.
        Assert.Empty((await new GateSignalsRule().CheckAsync(ContextOf(AfterDrop, Every("warning"), Every("suggestion")), Token)).Findings);
        Assert.Empty((await new GateSignalsRule().CheckAsync(ContextOf(AfterDrop, Every("warning"), Every("suggestion"), order: [FileB, FileA]), Token)).Findings);
    }

    [Fact]
    public async Task When_two_files_set_it_the_later_error_wins_over_the_earlier_warningAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf(AfterDrop, Every("error"), Every("warning")), Token);

        Assert.Contains("under error", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_later_file_that_does_not_set_it_leaves_the_earlier_value_in_forceAsync()
    {
        RuleOutcome outcome = await new GateSignalsRule().CheckAsync(ContextOf(AfterDrop, "dotnet_diagnostic.CA9.severity = error\n", Every("error")), Token);

        Assert.Contains("under error", Assert.Single(outcome.Findings).Message, StringComparison.Ordinal);
    }
}
