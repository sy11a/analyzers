using System.Globalization;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// The parser alone: a full valid manifest comes out in the model, every field of it.
/// </summary>
public sealed class ManifestParserTests
{
    private static ArchitectureManifest ParseFixture(string name)
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "manifests", "valid", name));
        ManifestParseResult result = ManifestParser.Parse(name, SourceText.From(text));
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Problems.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Span.Start.Line}: {p.Message}"))));
        return Assert.IsType<ArchitectureManifest>(result.Manifest);
    }

    private static string[] Patterns(ManifestModule module) => [.. module.Patterns.Select(p => p.Pattern)];

    [Fact]
    public void FullManifest_RoundTripsIntoTheModel()
    {
        ArchitectureManifest manifest = ParseFixture("full.yaml");

        Assert.Equal(1, manifest.Version);
        Assert.Equal("clean-architecture", manifest.Style);

        Assert.Equal<string>(["Billing", "Shipping"], manifest.Modules.Select(m => m.Name), StringComparer.Ordinal);
        Assert.Equal<string>(["Acme.Billing", "Acme.Billing.*"], Patterns(manifest.Modules[0]), StringComparer.Ordinal);
        Assert.Equal<string>(["Acme.Shipping.*"], Patterns(manifest.Modules[1]), StringComparer.Ordinal);

        Assert.Equal<string>(["Domain", "Application"], manifest.Layers.Select(l => l.Name), StringComparer.Ordinal);
        ManifestLayer domain = manifest.Layers[0];
        Assert.Equal<string>(["Acme.*.Domain"], domain.Namespaces.Select(n => n.Pattern), StringComparer.Ordinal);
        Assert.Equal<string>(["T:System.Threading.Thread", "M:System.Guid.NewGuid"], domain.Deny, StringComparer.Ordinal);
        Assert.Empty(domain.Shapes);
        ManifestLayer application = manifest.Layers[1];
        Assert.Equal<string>(["Acme.*.Application", "Acme.Application.*"], application.Namespaces.Select(n => n.Pattern), StringComparer.Ordinal);
        Assert.Empty(application.Deny);

        ManifestSet persistence = Assert.Single(manifest.Sets);
        Assert.Equal("persistence", persistence.Name);
        Assert.Equal<string>(["N:Microsoft.EntityFrameworkCore", "N:Microsoft.EntityFrameworkCore.*", "T:Acme.Db.Context"], persistence.Allow.Select(a => a.Id), StringComparer.Ordinal);
        Assert.Equal<string?>(["Microsoft.EntityFrameworkCore", "Microsoft.EntityFrameworkCore.*", null], persistence.Allow.Select(a => a.Pattern?.Pattern), StringComparer.Ordinal);
        Assert.Equal<string>(["M:Microsoft.EntityFrameworkCore.DbContext.SaveChanges"], persistence.Deny, StringComparer.Ordinal);
    }

    [Fact]
    public void FullManifest_RoundTripsItsRules()
    {
        ArchitectureManifest manifest = ParseFixture("full.yaml");

        Assert.Equal(3, manifest.Rules.Length);

        ManifestRule pure = manifest.Rules[0];
        Assert.Equal("Domain", pure.From);
        Assert.Equal("pure-domain", pure.Principle);
        Assert.False(pure.Debt);
        Assert.Null(pure.Reason);
        Assert.Equal(
            [
                (RuleTargetKind.PackagedSet, "dotnet-core"),
                (RuleTargetKind.ModulePlaceholder, "[Module]"),
                (RuleTargetKind.Set, "persistence"),
                (RuleTargetKind.NamespacePattern, "Acme.Shared.*"),
            ],
            pure.To.Select(t => (t.Kind, t.Value)));

        ManifestRule debt = manifest.Rules[1];
        Assert.Equal("Application", debt.From);
        Assert.Equal("layered-dependencies", debt.Principle);
        Assert.True(debt.Debt);
        Assert.Equal("migration pending", debt.Reason);
        Assert.Equal(
            [
                (RuleTargetKind.PackagedSet, "dotnet-host"),
                (RuleTargetKind.Layer, "Domain"),
                (RuleTargetKind.OtherPlaceholder, "[Other]"),
                (RuleTargetKind.Module, "Billing"),
            ],
            debt.To.Select(t => (t.Kind, t.Value)));

        ManifestRule anywhere = manifest.Rules[2];
        Assert.Equal("*", anywhere.From);
        Assert.False(anywhere.Debt);
        Assert.Null(anywhere.Reason);
        RuleTarget only = Assert.Single(anywhere.To);
        Assert.Equal(RuleTargetKind.NamespacePattern, only.Kind);
        Assert.Equal("System", only.Value);
    }

    [Fact]
    public void FullManifest_RoundTripsItsMetricDebt()
    {
        ArchitectureManifest manifest = ParseFixture("full.yaml");

        Assert.Equal(2, manifest.MetricDebt.Length);

        MetricDebtEntry all = manifest.MetricDebt[0];
        Assert.Equal("Acme.Billing", all.Project);
        Assert.Equal("M:Acme.Billing.Invoice.Total", all.Symbol);
        Assert.Equal(24, all.CyclomaticComplexity);
        Assert.Equal(8, all.MaintainabilityIndex);
        Assert.Equal(100, all.ClassCoupling);
        Assert.Equal(6, all.DepthOfInheritance);

        MetricDebtEntry one = manifest.MetricDebt[1];
        Assert.Equal("Acme.Shipping", one.Project);
        Assert.Equal("T:Acme.Shipping.Router", one.Symbol);
        Assert.Null(one.CyclomaticComplexity);
        Assert.Null(one.MaintainabilityIndex);
        Assert.Equal(0, one.ClassCoupling);
        Assert.Null(one.DepthOfInheritance);
    }

    [Theory]
    [InlineData("[aggregate, value-object]", "aggregate,value-object")]
    [InlineData("[value-object, aggregate]", "value-object,aggregate")]
    [InlineData("[value-object]", "value-object")]
    [InlineData("[]", "")]
    public void TheShapesOfALayer_ParseInOrder(string shapes, string expectedList)
    {
        string[] expected = expectedList.Split(',', StringSplitOptions.RemoveEmptyEntries);
        ManifestParseResult result = ManifestParser.Parse("m.yaml", SourceText.From($"version: 1\nlayers:\n  Domain:\n    namespaces: [A]\n    shapes: {shapes}\nrules: []\n"));

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Problems.Select(p => p.Message)));
        Assert.Equal<string>(expected, Assert.IsType<ArchitectureManifest>(result.Manifest).Layers[0].Shapes, StringComparer.Ordinal);
    }

    [Fact]
    public void ShapeDebt_RoundTripsIntoTheModel()
    {
        ArchitectureManifest manifest = ParseFixture("shape-debt.yaml");

        Assert.Equal<string>(["aggregate", "value-object"], manifest.Layers[0].Shapes, StringComparer.Ordinal);
        Assert.Empty(manifest.MetricDebt);
        Assert.Equal(3, manifest.ShapeDebt.Length);

        ShapeDebtEntry type = manifest.ShapeDebt[0];
        Assert.Equal("Acme.Billing", type.Project);
        Assert.Equal("T:Acme.Billing.Domain.Invoice", type.Symbol);
        Assert.Equal("SYA0201", type.Rule);
        Assert.Equal(7, type.Span.Start.Line);

        ShapeDebtEntry setter = manifest.ShapeDebt[1];
        Assert.Equal("P:Acme.Billing.Domain.Invoice.Total", setter.Symbol);
        Assert.Equal("SYA0203", setter.Rule);
        Assert.Equal(10, setter.Span.Start.Line);

        ShapeDebtEntry collection = manifest.ShapeDebt[2];
        Assert.Equal("P:Acme.Billing.Domain.Invoice.Total", collection.Symbol);
        Assert.Equal("SYA0204", collection.Rule);
    }

    [Fact]
    public void MinimalManifest_HasEmptyCollectionsAndNoStyle()
    {
        ArchitectureManifest manifest = ParseFixture("minimal.yaml");

        Assert.Equal(1, manifest.Version);
        Assert.Null(manifest.Style);
        Assert.All<System.Collections.IEnumerable>(
            [manifest.Modules, manifest.Layers, manifest.Sets, manifest.Rules, manifest.MetricDebt, manifest.ShapeDebt],
            list => Assert.Empty(list));
    }

    [Fact]
    public void TheGlobalPattern_IsValidInALayerAndInAModule()
    {
        ArchitectureManifest manifest = ParseFixture("global-namespace.yaml");

        ManifestModule host = Assert.Single(manifest.Modules);
        Assert.Equal<string>(["<global>", "Acme.Host"], Patterns(host), StringComparer.Ordinal);
        Assert.Equal<bool>([true, false], host.Patterns.Select(p => p.IsGlobal));
        Assert.Equal<string>(["<global>"], manifest.Layers[0].Namespaces.Select(n => n.Pattern), StringComparer.Ordinal);
        Assert.True(manifest.Layers[0].Namespaces[0].IsGlobal);
        Assert.Equal<bool>([false, true], manifest.Layers[1].Namespaces.Select(n => n.IsGlobal));
    }

    [Theory]
    [InlineData("rules:\n  - from: '*'\n    to: ['N:<global>']\n    principle: p\n", 3)]
    [InlineData("sets:\n  s:\n    allow: ['N:<global>']\nrules: []\n", 3)]
    [InlineData("layers:\n  L:\n    namespaces: [A]\n    deny: ['N:<global>']\nrules: []\n", 4)]
    [InlineData("layers:\n  L:\n    namespaces: ['<Global>']\nrules: []\n", 3)]
    [InlineData("layers:\n  L:\n    namespaces: ['<global>.A']\nrules: []\n", 3)]
    [InlineData("modules:\n  M: ['A.<global>']\nrules: []\n", 2)]
    public void TheGlobalPatternOutsideAList_IsOneProblemAtItsLine(string body, int line)
    {
        ManifestParseResult result = ManifestParser.Parse("m.yaml", SourceText.From("version: 1\n" + body));

        Assert.False(result.Success);
        ManifestProblem problem = Assert.Single(result.Problems);
        Assert.Equal(line, problem.Span.Start.Line);
        Assert.Contains("invalid", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RulesBeforeTheNamesTheyUse_StillResolve()
    {
        ArchitectureManifest manifest = ParseFixture("rules-before-definitions.yaml");

        ManifestRule rule = Assert.Single(manifest.Rules);
        Assert.Equal("Domain", rule.From);
        Assert.Equal([(RuleTargetKind.ModulePlaceholder, "[Module]"), (RuleTargetKind.Module, "Billing")], rule.To.Select(t => (t.Kind, t.Value)));
    }

    [Fact]
    public void ProblemsCarryTheirPosition()
    {
        ManifestParseResult result = ManifestParser.Parse("m.yaml", SourceText.From("version: 1\nrules: []\nbogus: 1\n"));

        Assert.False(result.Success);
        Assert.Null(result.Manifest);
        ManifestProblem problem = Assert.Single(result.Problems);
        Assert.Equal(2, problem.Span.Start.Line);
    }

    [Fact]
    public void NullArguments_Throw()
    {
        _ = Assert.Throws<ArgumentNullException>(() => ManifestParser.Parse(null!, SourceText.From(string.Empty)));
        _ = Assert.Throws<ArgumentNullException>(() => ManifestParser.Parse("m.yaml", null!));
    }

    [Theory]
    [InlineData("", "the manifest is empty")]
    [InlineData("- a\n- b\n", "the manifest root must be a mapping")]
    [InlineData("just a string\n", "the manifest root must be a mapping")]
    public void NonMappingRoots_AreOneProblem(string text, string fragment)
    {
        ManifestParseResult result = ManifestParser.Parse("m.yaml", SourceText.From(text));

        Assert.False(result.Success);
        ManifestProblem problem = Assert.Single(result.Problems);
        Assert.Contains(fragment, problem.Message, StringComparison.Ordinal);
    }
}
