using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Pack;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The names the Cut list shows (0005 R-002 item 4): the section builders give every item a unique name, so the names agree with the count.
/// </summary>
public sealed class PackCutNamesTests
{
    private const string Manifest =
        "version: 1\n"
        + "layers:\n"
        + "  Domain:\n"
        + "    namespaces: [\"App.Domain.*\"]\n"
        + "  Shared:\n"
        + "    namespaces: [\"App.Shared\"]\n"
        + "  Legacy:\n"
        + "    namespaces: [\"App.Legacy\"]\n"
        + "rules:\n"
        + "  - from: Domain\n"
        + "    to: [Shared]\n"
        + "    principle: layering\n"
        + "    debt: true\n"
        + "    reason: \"one\"\n"
        + "  - from: Domain\n"
        + "    to: [Legacy]\n"
        + "    principle: layering\n"
        + "    debt: true\n"
        + "    reason: \"two\"\n";

    private static TouchedSet Touched => new([], [new TouchedNamespace("App.Domain.Orders")]);

    [Fact]
    public void Sections_NameTwoRulesWithTheSameFromAndPrincipleByDistinctNames()
    {
        ArchitectureManifest manifest = RulePassHarness.ParseManifest(Manifest);
        RuleEngine engine = new(manifest);

        PackSection rules = RulesSectionBuilder.Build(Touched, manifest, engine);
        PackSection debt = DebtSectionBuilder.Build(Touched, manifest, engine, profileMode: false);

        Assert.Equal(["Domain/layering#1", "Domain/layering#2", "diagram"], rules.Items.Select(item => item.Name), StringComparer.Ordinal);
        Assert.Equal(["rule/Domain/layering#1", "rule/Domain/layering#2"], debt.Items.Select(item => item.Name), StringComparer.Ordinal);
    }

    [Fact]
    public async Task Pack_UnderATinyBudgetListsEveryCutRuleByItsOwnNameAndTheCountAgreesAsync()
    {
        ArchitectureManifest manifest = RulePassHarness.ParseManifest(Manifest);
        RuleEngine engine = new(manifest);
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp("namespace App.Domain.Orders { public class Order { } }"), TestContext.Current.CancellationToken);

        string text = (await PackOutput.BuildForPackAsync(Touched, manifest, engine, solution.Loaded, RulePassHarness.RepositoryRoot, budgetTokens: 1, profileMode: false, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");

        Assert.Contains("## Cut\n", text, StringComparison.Ordinal);
        Assert.Contains("- Rules: 3 (Domain/layering#1, Domain/layering#2, diagram)\n", text, StringComparison.Ordinal);
        Assert.Contains("- Debt: 2 (rule/Domain/layering#1, rule/Domain/layering#2)\n", text, StringComparison.Ordinal);
    }
}
