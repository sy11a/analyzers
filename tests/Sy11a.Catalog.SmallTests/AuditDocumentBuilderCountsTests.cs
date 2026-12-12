using Sy11a.Catalog.Cli;

namespace Sy11a.Catalog.SmallTests;

/// <summary>
/// The per-rule count maps of the audit document (<c>AuditDocumentBuilder.PositiveCounts</c>, through <c>Build</c>): the
/// by-repository and the suppressed counter each come out as one map of the counted repositories, in ordinal name order.
/// </summary>
public sealed class AuditDocumentBuilderCountsTests
{
    private static AuditDocument Build(params RuleState[] states)
    {
        AuditInputs inputs = new(
            "/repo",
            new CatalogDocument(),
            [],
            [with(global::System.StringComparer.Ordinal)],
            [],
            UsePolicy: false,
            NoFetch: true,
            AtShas: null);
        AuditResults results = new(
            states.ToDictionary(s => s.Package + "|" + s.Id, StringComparer.Ordinal),
            [with(global::System.StringComparer.Ordinal)],
            [with(global::System.StringComparer.Ordinal)],
            []);
        return AuditDocumentBuilder.Build(inputs, results);
    }

    private static void Count(Counter counter, string repository, int times)
    {
        for (int i = 0; i < times; i++)
        {
            counter.Increment(repository);
        }
    }

    [Fact]
    public void The_counts_of_each_counter_come_out_per_repository_in_ordinal_order()
    {
        RuleState state = new("CA1000", "pkg");
        Count(state.ByRepository, "zeta", 1);
        Count(state.ByRepository, "Alpha", 3);
        Count(state.ByRepository, "alpha", 2);
        Count(state.Suppressed, "mid", 4);
        Count(state.Suppressed, "Mid", 1);

        RuleOutput rule = Assert.Single(Build(state).Rules);

        Assert.Equal(["Alpha", "alpha", "zeta"], rule.ByRepository.Keys, StringComparer.Ordinal);
        Assert.Equal([3, 2, 1], rule.ByRepository.Values);
        Assert.Equal(["Mid", "mid"], rule.Suppressed.Keys, StringComparer.Ordinal);
        Assert.Equal([1, 4], rule.Suppressed.Values);
        Assert.Equal(6, rule.Hits);
    }

    [Fact]
    public void The_two_counters_are_independent_and_an_uncounted_one_is_an_empty_map()
    {
        RuleState state = new("CA1001", "pkg");
        Count(state.ByRepository, "a", 2);

        RuleOutput rule = Assert.Single(Build(state).Rules);

        KeyValuePair<string, int> only = Assert.Single(rule.ByRepository);
        Assert.Equal("a", only.Key, StringComparer.Ordinal);
        Assert.Equal(2, only.Value);
        Assert.Empty(rule.Suppressed);
        Assert.Equal(2, rule.Hits);
    }

    [Fact]
    public void A_rule_nothing_counted_has_empty_maps_and_zero_hits()
    {
        RuleOutput rule = Assert.Single(Build(new RuleState("CA1002", "pkg")).Rules);

        Assert.Empty(rule.ByRepository);
        Assert.Empty(rule.Suppressed);
        Assert.Equal(0, rule.Hits);
    }

    [Fact]
    public void Suppressed_hits_do_not_count_into_the_total()
    {
        RuleState state = new("CA1003", "pkg");
        Count(state.Suppressed, "a", 5);

        RuleOutput rule = Assert.Single(Build(state).Rules);

        Assert.Equal(0, rule.Hits);
        Assert.Empty(rule.ByRepository);
        KeyValuePair<string, int> only = Assert.Single(rule.Suppressed);
        Assert.Equal("a", only.Key, StringComparer.Ordinal);
        Assert.Equal(5, only.Value);
    }
}
