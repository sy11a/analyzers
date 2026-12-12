using Microsoft.CodeAnalysis;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// The rules of the draft (0004 Shape 4 step 5): own layers, the packaged sets, and <c>N:</c> targets for the rest.
/// </summary>
public sealed class InitDrafterRuleTests
{
    private const string Shared = "namespace App.Shared { public class Money { } }\n";

    private static async Task<DraftOutcome.Ok> DraftAsync(string source, params MetadataReference[] references)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [new ProjectSpec("App", IsTest: false, [new SourceFile("App.cs", source)], References: references)],
            TestContext.Current.CancellationToken);
        return await Draft.OkAsync(solution, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Rule_ALayerThatUsesAnotherSourceLayerAllowsItAsync()
    {
        DraftOutcome.Ok ok = await DraftAsync(Shared + "namespace App.Domain { public class Order { public App.Shared.Money Total; } }");

        RuleSpec rule = Draft.RuleOf(ok.Draft, "App-Domain");

        Assert.Equal(["App-Shared"], rule.To);
        Assert.DoesNotContain(ok.Draft.Rules, r => r.From is "App-Shared");
    }

    [Fact]
    public async Task Rule_ALayerUsingOnlyItsOwnNamespaceGetsNoRuleAndTheDraftHasNoRulesAtAllAsync()
    {
        DraftOutcome.Ok ok = await DraftAsync("namespace App.Domain { public class A { public B Other; } public class B { } }");

        Draft.AssertLayerNames(ok.Draft, "App-Domain");
        Assert.Empty(ok.Draft.Rules);
        Assert.Contains("rules: []\n", InitYamlWriter.Write(ok.Draft), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rule_ALayerUsingOnlySystemAndLinqAllowsDotnetCoreAsync()
    {
        DraftOutcome.Ok ok = await DraftAsync(
            "using System.Collections.Generic;\nusing System.Linq;\nnamespace App.Core { public class C { public int Count(IEnumerable<int> e) => e.Count(); } }");

        Assert.Equal(["@dotnet-core"], Draft.RuleOf(ok.Draft, "App-Core").To);
    }

    [Fact]
    public async Task Rule_ALayerAlsoUsingSystemIoAllowsDotnetHostAndNoNamespaceTargetAsync()
    {
        DraftOutcome.Ok ok = await DraftAsync(
            "using System.Linq;\nnamespace App.Host { public class H { public bool Has(string p) => System.IO.File.Exists(p) && new[] { 1 }.Any(); } }");

        RuleSpec rule = Draft.RuleOf(ok.Draft, "App-Host");

        Assert.Equal(["@dotnet-host"], rule.To);
        Assert.DoesNotContain("N:System.IO", rule.To, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("System.Console.WriteLine(\"x\");")]
    [InlineData("_ = System.DateTime.Now;")]
    public async Task Rule_ALayerUsingAnApiCoreDeniesGetsTheHostSetAsync(string statement)
    {
        DraftOutcome.Ok ok = await DraftAsync($"namespace App.Bad {{ public class B {{ public void Go() {{ {statement} }} }} }}");

        Assert.Equal(["@dotnet-host"], Draft.RuleOf(ok.Draft, "App-Bad").To, StringComparer.Ordinal);
    }

    [Fact]
    public async Task Rule_AnApiCoreDeniesNextToOtherNamespacesGetsOnlyTheHostSetAsync()
    {
        DraftOutcome.Ok ok = await DraftAsync(
            "using System.Linq;\nnamespace App.Bad { public class B { public int Go() { System.Console.WriteLine(1); return new[] { 1 }.Count(); } } }");

        Assert.Equal(["@dotnet-host"], Draft.RuleOf(ok.Draft, "App-Bad").To);
    }

    [Fact]
    public async Task Rule_AnApiCoreDeniesNextToAnExternalLibraryGetsTheHostSetAndTheLibraryNamespaceAsync()
    {
        MetadataReference library = InMemorySolution.Library("Acme.Lib", "namespace Acme.Lib { public class Thing { } }", TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await DraftAsync(
            "namespace App.Bad { public class B { public Acme.Lib.Thing T; public void Go() { System.Console.WriteLine(1); } } }",
            library);

        Assert.Equal(["@dotnet-host", "N:Acme.Lib"], Draft.RuleOf(ok.Draft, "App-Bad").To);
    }

    [Fact]
    public async Task Rule_AnExternalNamespaceBecomesANamespaceTargetNextToTheSetAsync()
    {
        MetadataReference library = InMemorySolution.Library("Acme.Lib", "namespace Acme.Lib { public class Thing { } }", TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await DraftAsync(
            "using System.Collections.Generic;\nnamespace App.Uses { public class U { public List<Acme.Lib.Thing> Things; } }",
            library);

        Assert.Equal(["@dotnet-core", "N:Acme.Lib"], Draft.RuleOf(ok.Draft, "App-Uses").To);
    }

    [Fact]
    public async Task Rule_TargetsAreSortedOrdinallyAndDeduplicatedAsync()
    {
        MetadataReference library = InMemorySolution.Library("Acme.Lib", "namespace Acme.Lib { public class Thing { } public class Other { } }", TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await DraftAsync(
            Shared + "namespace App.Domain { public class D { public Acme.Lib.Thing A; public Acme.Lib.Other B; public App.Shared.Money M1; public App.Shared.Money M2; public System.Collections.Generic.List<int> L; } }",
            library);

        Assert.Equal(["@dotnet-core", "App-Shared", "N:Acme.Lib"], Draft.RuleOf(ok.Draft, "App-Domain").To);
    }

    [Fact]
    public async Task Rule_RulesAreOneLayerEachAndSortedByLayerAsync()
    {
        DraftOutcome.Ok ok = await DraftAsync(
            Shared + "namespace App.Zeta { public class Z { public App.Shared.Money M; } }\nnamespace App.Alpha { public class A { public App.Shared.Money M; } }");

        Assert.Equal(["App-Alpha", "App-Zeta"], ok.Draft.Rules.Select(r => r.From).Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.All(ok.Draft.Rules, r => Assert.Equal(["App-Shared"], r.To));
    }

    [Fact]
    public async Task Rule_TestProjectsGiveNoUsesAndSoNoRuleAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [
                new ProjectSpec("App", IsTest: false, [new SourceFile("App.cs", Shared)]),
                new ProjectSpec(
                    "App.Tests",
                    IsTest: true,
                    [new SourceFile("Tests.cs", "namespace App.Domain.Tests { public class T { public App.Shared.Money M; public int Go() => System.Linq.Enumerable.Count(new[] { 1 }); } }")],
                    ProjectReferences: ["App"]),
            ],
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        Assert.Empty(ok.Draft.Rules);
        Assert.Empty(ok.Uses);
    }

    [Fact]
    public async Task Rule_AUseAcrossTwoSourceProjectsTargetsTheLayerOfTheOtherAsync()
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [
                new ProjectSpec("Shared", IsTest: false, [new SourceFile("Shared.cs", Shared)]),
                new ProjectSpec("App", IsTest: false, [new SourceFile("App.cs", "namespace App.Domain { public class D { public App.Shared.Money M; } }")], ProjectReferences: ["Shared"]),
            ],
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        Assert.Equal(["App-Shared"], Draft.RuleOf(ok.Draft, "App-Domain").To);
    }

    [Theory]
    [InlineData("Gen.g.cs", "namespace Gen { public class G { public App.Kept.K Field; } }", null, false)]
    [InlineData("Gen.designer.cs", "namespace Gen { public class G { public App.Kept.K Field; } }", null, false)]
    [InlineData("Gen.cs", "// <auto-generated>\nnamespace Gen { public class G { public App.Kept.K Field; } }", null, false)]
    [InlineData("Gen.cs", "namespace Gen { public class G { public App.Kept.K Field; } }", "[Gen.cs]\ngenerated_code = true\n", false)]
    [InlineData("Gen.g.cs", "namespace Gen { public class G { public App.Kept.K Field; } }", "[Gen.g.cs]\ngenerated_code = false\n", true)]
    [InlineData("Gen.cs", "namespace Gen { public class G { public App.Kept.K Field; } }", null, true)]
    public async Task Draft_SkipsGeneratedTreesAsync(string fileName, string text, string? editorConfig, bool kept)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(
            [
                new ProjectSpec(
                    "App",
                    IsTest: false,
                    [new SourceFile("Kept.cs", "namespace App.Kept { public class K { } }"), new SourceFile(fileName, text)],
                    EditorConfig: editorConfig is null ? null : "root = true\n" + editorConfig),
            ],
            TestContext.Current.CancellationToken);

        DraftOutcome.Ok ok = await Draft.OkAsync(solution, TestContext.Current.CancellationToken);

        if (kept)
        {
            Draft.AssertLayerNames(ok.Draft, "App-Kept", "Gen");
            Assert.Equal(["App-Kept"], Draft.RuleOf(ok.Draft, "Gen").To);
        }
        else
        {
            Draft.AssertLayerNames(ok.Draft, "App-Kept");
            Assert.Empty(ok.Draft.Rules);
        }
    }
}
