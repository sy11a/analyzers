using Microsoft.CodeAnalysis;
using Sy11a.Catalog.Analysis;
using Sy11a.Catalog.Cli;
using Sy11a.Catalog.Model;

namespace Sy11a.Catalog.SmallTests;

/// <summary>
/// <see cref="RuleCatalogBuilder.Build"/> over hand-made load outcomes: the owner of each analyzer DLL (an unidentifiable one
/// is skipped with a warning), the skipped type names, the code fixes per package, the compiler ids left out, the decisions,
/// and the one entry per (id, package). The analyzer DLLs sit on SDK paths, which need no file. The warning goes to the
/// process-wide console, so the class runs in the console collection.
/// </summary>
[Collection(ProgramMainConsoleSerial.Name)]
public sealed class RuleCatalogBuilderTests
{
    private const string SdkVersion = "11.0.100";
    private const string NetAnalyzersDll = "/usr/lib64/dotnet/sdk/11.0.100/Sdks/Microsoft.NET.Sdk/analyzers/cs/Microsoft.CodeAnalysis.CSharp.NetAnalyzers.dll";
    private const string NetAnalyzersSecondDll = "/usr/lib64/dotnet/sdk/11.0.100/Sdks/Microsoft.NET.Sdk/analyzers/cs/Microsoft.CodeAnalysis.NetAnalyzers.dll";
    private const string CodeStyleDll = "/usr/lib64/dotnet/sdk/11.0.100/Sdks/Microsoft.NET.Sdk/codestyle/cs/Microsoft.CodeAnalysis.CSharp.CodeStyle.dll";
    private const string PolicyDll = "/repo/src/Sy11a.Analyzers.Policy/bin/Release/netstandard2.0/Sy11a.Analyzers.Policy/Sy11a.Analyzers.Policy.dll";
    private const string UnknownDll = "/opt/elsewhere/Unknown.dll";

    private static readonly Dictionary<string, Decision> _noDecisions = [with(StringComparer.Ordinal)];

    private static DiagnosticDescriptor Rule(string id, string title = "title", DiagnosticSeverity severity = DiagnosticSeverity.Warning, bool enabled = true)
        => new(id, title, "message", "Category", severity, enabled, description: "description of " + id, helpLinkUri: "https://example.invalid/" + id);

    private static AnalyzerInfo Analyzer(string typeName, params DiagnosticDescriptor[] descriptors) => new(descriptors, SupportsCSharp: true, typeName);

    private static CodeFixInfo Fix(bool fixAll, params string[] ids) => new(ids, fixAll, "Fix");

    private static LoadOutcome Outcome(string path, AnalyzerInfo[] analyzers, CodeFixInfo[]? fixes = null, string[]? skipped = null)
        => new(path, analyzers, fixes ?? [], [], skipped ?? []);

    private static (RuleCatalog Catalog, string Error) Build(IReadOnlyList<LoadOutcome> outcomes, IReadOnlyDictionary<string, Decision>? decisions = null, Source? sy11aSource = null)
    {
        TextWriter original = Console.Error;
        using StringWriter error = new();
        Console.SetError(error);
        try
        {
            RuleCatalog catalog = RuleCatalogBuilder.Build(outcomes, decisions ?? _noDecisions, SdkVersion, sy11aSource);
            return (catalog, error.ToString());
        }
        finally
        {
            Console.SetError(original);
        }
    }

    [Fact]
    public void AnSdkAnalyzer_IsOneEntryCarryingTheDescriptorAndTheDefaultErrorDecision()
    {
        (RuleCatalog catalog, string error) = Build([Outcome(NetAnalyzersDll, [Analyzer("A", Rule("CA1000", "Do it", DiagnosticSeverity.Info, enabled: false))])]);

        RuleEntry entry = Assert.Single(catalog.Rules);
        Assert.Equal(
            new RuleEntry("CA1000", "SDK NetAnalyzers", "Do it", "Category", "description of CA1000", "https://example.invalid/CA1000", "Info", EnabledByDefault: false, HasCodeFix: false, FixAll: false, new Decision(GlobalConfigPolicy.ErrorSeverity, Reason: null)),
            entry);
        Assert.Equal(1, catalog.PerPackage["SDK NetAnalyzers"]);
        Assert.Empty(catalog.SkippedTypes);
        Assert.Empty(error);
    }

    [Fact]
    public void ADecisionOfThePolicy_IsTheEntrysDecision()
    {
        Decision none = new(GlobalConfigPolicy.NoneSeverity, "noise");

        (RuleCatalog catalog, _) = Build([Outcome(NetAnalyzersDll, [Analyzer("A", Rule("CA1000"), Rule("CA1001"))])], new Dictionary<string, Decision>(StringComparer.Ordinal) { ["CA1001"] = none });

        Assert.Equal(GlobalConfigPolicy.ErrorSeverity, catalog.Rules[0].Decision.Severity);
        Assert.Equal(none, catalog.Rules[1].Decision);
    }

    [Fact]
    public void AnUnidentifiableDll_IsSkippedWithAWarningAndTheOthersStay()
    {
        (RuleCatalog catalog, string error) = Build(
        [
            Outcome(UnknownDll, [Analyzer("X", Rule("XX0001"))], [Fix(fixAll: true, "XX0001")], ["Skipped.FromUnknown"]),
            Outcome(NetAnalyzersDll, [Analyzer("A", Rule("CA1000"))]),
        ]);

        Assert.Equal("CA1000", Assert.Single(catalog.Rules).Id);
        Assert.Empty(catalog.SkippedTypes);
        Assert.StartsWith("warning: Unable to identify the package owning analyzer DLL '" + UnknownDll + "'.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInTreeSy11aAnalyzer_BelongsToTheGivenSourceAndIsSkippedWithoutOne()
    {
        LoadOutcome policy = Outcome(PolicyDll, [Analyzer("P", Rule("SYG0001"))]);

        (RuleCatalog owned, string ownedError) = Build([policy], sy11aSource: new Source("Sy11a.Analyzers", "9.9.9"));
        (RuleCatalog unowned, string unownedError) = Build([policy]);

        Assert.Equal("Sy11a.Analyzers", Assert.Single(owned.Rules).Package);
        Assert.Empty(ownedError);
        Assert.Empty(unowned.Rules);
        Assert.Contains(PolicyDll, unownedError, StringComparison.Ordinal);
    }

    [Fact]
    public void SkippedTypeNames_AreCollectedOnceInOrdinalOrderWithoutTheEmptyOnes()
    {
        (RuleCatalog catalog, _) = Build(
        [
            Outcome(NetAnalyzersDll, [], skipped: ["b.Type", string.Empty, "A.Type"]),
            Outcome(CodeStyleDll, [], skipped: ["b.Type", "C.Type"]),
        ]);

        Assert.Equal(["A.Type", "C.Type", "b.Type"], catalog.SkippedTypes);
        Assert.Empty(catalog.Rules);
    }

    [Fact]
    public void CodeFixes_MarkTheirIdsAndAFixAllOfAnyProviderOfThePackageWins()
    {
        (RuleCatalog catalog, _) = Build(
        [
            Outcome(NetAnalyzersDll, [Analyzer("A", Rule("CA1000"), Rule("CA1001"), Rule("CA1002"))], [Fix(fixAll: false, "CA1000", string.Empty), Fix(fixAll: true, "CA1000", "CA1001")]),
            Outcome(NetAnalyzersSecondDll, [Analyzer("B", Rule("CA1003"))], [Fix(fixAll: false, "CA1001", "CA1003")]),
        ]);

        Assert.Equal(
            [("CA1000", true, true), ("CA1001", true, true), ("CA1002", false, false), ("CA1003", true, false)],
            catalog.Rules.Select(r => (r.Id, r.HasCodeFix, r.FixAll)));
    }

    [Fact]
    public void ACodeFixOfAnotherPackage_DoesNotMarkTheRule()
    {
        (RuleCatalog catalog, _) = Build(
        [
            Outcome(NetAnalyzersDll, [Analyzer("A", Rule("IDE0001"))]),
            Outcome(CodeStyleDll, [Analyzer("C", Rule("IDE0001"))], [Fix(fixAll: true, "IDE0001")]),
        ]);

        Assert.Equal(
            [("IDE0001", "SDK CodeStyle", true), ("IDE0001", "SDK NetAnalyzers", false)],
            catalog.Rules.Select(r => (r.Id, r.Package, r.HasCodeFix)));
        Assert.Equal(1, catalog.PerPackage["SDK CodeStyle"]);
        Assert.Equal(1, catalog.PerPackage["SDK NetAnalyzers"]);
    }

    [Fact]
    public void CompilerIdsAndNullDescriptors_AreLeftOut()
    {
        (RuleCatalog catalog, _) = Build([Outcome(NetAnalyzersDll, [Analyzer("A", Rule("CS8019"), Rule("BC42024"), null!, Rule("CA1000"))])]);

        Assert.Equal("CA1000", Assert.Single(catalog.Rules).Id);
    }

    [Fact]
    public void AnIdTwiceInOnePackage_IsOneEntryFromTheOrdinallyFirstTypeAndItsFirstDescriptor()
    {
        (RuleCatalog catalog, _) = Build(
        [
            Outcome(NetAnalyzersDll, [Analyzer("Zed", Rule("CA1000", "from Zed")), Analyzer("Alpha", Rule("CA1000", "first of Alpha"), Rule("CA1000", "second of Alpha"))]),
        ]);

        Assert.Equal("first of Alpha", Assert.Single(catalog.Rules).Title);
        Assert.Equal(1, catalog.PerPackage["SDK NetAnalyzers"]);
    }

    [Fact]
    public void TheEntries_AreOrderedByIdThenPackageAndCountedPerPackage()
    {
        (RuleCatalog catalog, _) = Build(
        [
            Outcome(CodeStyleDll, [Analyzer("C", Rule("IDE0002"), Rule("CA1000"))]),
            Outcome(NetAnalyzersDll, [Analyzer("A", Rule("CA1000"), Rule("CA2000"))]),
        ]);

        Assert.Equal(
            [("CA1000", "SDK CodeStyle"), ("CA1000", "SDK NetAnalyzers"), ("CA2000", "SDK NetAnalyzers"), ("IDE0002", "SDK CodeStyle")],
            catalog.Rules.Select(r => (r.Id, r.Package)));
        Assert.Equal(2, catalog.PerPackage["SDK CodeStyle"]);
        Assert.Equal(2, catalog.PerPackage["SDK NetAnalyzers"]);
    }
}
