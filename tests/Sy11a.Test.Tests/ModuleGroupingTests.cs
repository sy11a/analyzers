using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Test.Mutation;

namespace Sy11a.Test.Tests;

public sealed class ModuleGroupingTests
{
    private static IReadOnlyList<MutationModuleScore> Group(
        IReadOnlyList<ManifestModule> modules,
        Func<string, int, string?> namespaceAt,
        params MutantResult[] mutants) =>
        ModuleGrouping.GroupByModule([MutationFixtures.Run(mutants)], modules, namespaceAt);

    private static Func<string, int, string?> Namespace(string? ns) => (_, _) => ns;

    private static MutantResult Mutant(string status) => MutationFixtures.Mutant("src/A.cs", 1, status);

    [Fact]
    public void A_mutant_goes_to_the_module_whose_pattern_matches_its_namespace()
    {
        MutationModuleScore score = Assert.Single(Group(
            [MutationFixtures.Module("Core", "Acme.Core"), MutationFixtures.Module("Web", "Acme.Web")],
            Namespace("Acme.Web"),
            Mutant("Killed"),
            Mutant("Survived")));

        Assert.Equal(new MutationModuleScore("Web", 0.5, 2), score);
    }

    [Fact]
    public void More_literal_segments_win_over_a_wildcard()
    {
        IReadOnlyList<MutationModuleScore> scores = Group(
            [MutationFixtures.Module("Wide", "Acme.*.Deep"), MutationFixtures.Module("Exact", "Acme.Core.Deep")],
            Namespace("Acme.Core.Deep"),
            Mutant("Killed"));

        Assert.Equal(["Exact"], [.. scores.Select(static s => s.Module)]);
    }

    [Fact]
    public void With_equal_literals_more_segments_win()
    {
        IReadOnlyList<MutationModuleScore> scores = Group(
            [MutationFixtures.Module("Short", "Acme.*"), MutationFixtures.Module("Long", "Acme.*.*")],
            Namespace("Acme.Core"),
            Mutant("Killed"));

        Assert.Equal(["Long"], [.. scores.Select(static s => s.Module)]);
    }

    [Fact]
    public void With_equal_specificity_the_first_declared_module_wins()
    {
        IReadOnlyList<MutationModuleScore> scores = Group(
            [MutationFixtures.Module("Earlier", "Acme.Core"), MutationFixtures.Module("Aardvark", "Acme.Core")],
            Namespace("Acme.Core"),
            Mutant("Killed"));

        Assert.Equal(["Earlier"], [.. scores.Select(static s => s.Module)]);
    }

    [Fact]
    public void A_global_pattern_matches_a_mutant_outside_any_namespace()
    {
        IReadOnlyList<MutationModuleScore> scores = Group(
            [MutationFixtures.Module("Core", "Acme.Core"), MutationFixtures.Module("Globals", "<global>")],
            Namespace(string.Empty),
            Mutant("Killed"));

        Assert.Equal(["Globals"], [.. scores.Select(static s => s.Module)]);
    }

    [Fact]
    public void A_mutant_matching_no_module_is_in_no_module()
        => Assert.Empty(Group([MutationFixtures.Module("Core", "Acme.Core")], Namespace("Other.Place"), Mutant("Killed")));

    [Fact]
    public void A_mutant_in_an_unindexed_file_is_in_no_module()
        => Assert.Empty(Group([MutationFixtures.Module("Globals", "<global>")], Namespace(ns: null), Mutant("Killed")));

    [Fact]
    public void A_module_without_a_counted_mutant_is_omitted()
    {
        IReadOnlyList<MutationModuleScore> scores = Group(
            [MutationFixtures.Module("Core", "Acme.Core"), MutationFixtures.Module("Web", "Acme.Web")],
            (file, _) => file is "src/Core.cs" ? "Acme.Core" : "Acme.Web",
            MutationFixtures.Mutant("src/Core.cs", 1, "Killed"),
            MutationFixtures.Mutant("src/Web.cs", 1, "Ignored"));

        Assert.Equal(["Core"], [.. scores.Select(static s => s.Module)]);
    }

    [Fact]
    public void Modules_are_ordered_by_name_ordinal()
    {
        IReadOnlyList<MutationModuleScore> scores = Group(
            [
                MutationFixtures.Module("beta", "Acme.B"),
                MutationFixtures.Module("Zed", "Acme.Z"),
                MutationFixtures.Module("alpha", "Acme.A"),
            ],
            (file, _) => file,
            MutationFixtures.Mutant("Acme.B", 1, "Killed"),
            MutationFixtures.Mutant("Acme.Z", 1, "Killed"),
            MutationFixtures.Mutant("Acme.A", 1, "Killed"));

        Assert.Equal(["Zed", "alpha", "beta"], [.. scores.Select(static s => s.Module)]);
    }

    [Fact]
    public void The_score_counts_killed_and_timeout_over_the_four_statuses()
    {
        MutationModuleScore score = Assert.Single(Group(
            [MutationFixtures.Module("Core", "Acme.Core")],
            Namespace("Acme.Core"),
            Mutant("Killed"),
            Mutant("Timeout"),
            Mutant("Survived"),
            Mutant("NoCoverage"),
            Mutant("Ignored")));

        Assert.Equal(new MutationModuleScore("Core", 0.5, 4), score);
    }

    [Fact]
    public void Mutants_of_every_run_are_pooled()
    {
        IReadOnlyList<MutationModuleScore> scores = ModuleGrouping.GroupByModule(
            [MutationFixtures.Run(Mutant("Killed")), MutationFixtures.Run(Mutant("Survived"))],
            [MutationFixtures.Module("Core", "Acme.Core")],
            Namespace("Acme.Core"));

        Assert.Equal([new MutationModuleScore("Core", 0.5, 2)], scores);
    }

    [Fact]
    public void No_manifest_modules_give_an_empty_list()
        => Assert.Empty(Group([], Namespace("Acme.Core"), Mutant("Killed")));

    [Fact]
    public void Null_arguments_throw()
    {
        _ = Assert.Throws<ArgumentNullException>(() => ModuleGrouping.GroupByModule(null!, [], Namespace("x")));
        _ = Assert.Throws<ArgumentNullException>(() => ModuleGrouping.GroupByModule([], null!, Namespace("x")));
        _ = Assert.Throws<ArgumentNullException>(() => ModuleGrouping.GroupByModule([], [], null!));
    }
}
