using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// What the review rounds pinned about the diagram, on an in-memory solution (the same <c>DiagramRenderer</c> the command calls).
/// </summary>
public sealed class ArchDiagramPinTests
{
    private const string LayerManifest =
        "version: 1\n"
        + "modules:\n"
        + "  Billing: [\"Shop.Billing.*\"]\n"
        + "  Catalog: [\"Shop.Catalog.*\"]\n"
        + "layers:\n"
        + "  BillingDomain:\n"
        + "    namespaces: [\"Shop.Billing.Domain\"]\n"
        + "  BillingInfra:\n"
        + "    namespaces: [\"Shop.Billing.Infra\"]\n"
        + "  Shared:\n"
        + "    namespaces: [\"Shop.Shared\"]\n"
        + "rules:\n"
        + "  - from: BillingInfra\n"
        + "    to: [BillingDomain, Catalog, Shared]\n"
        + "    principle: p\n"
        + "  - from: Catalog\n"
        + "    to: [Shared]\n"
        + "    principle: p\n";

    private const string LayerSource =
        "namespace Shop.Billing.Domain { public class Order { public Shop.Billing.Infra.Gateway Gateway = null!; public Shop.Catalog.Item Item = null!; } }\n"
        + "namespace Shop.Billing.Infra { public class Gateway { public Shop.Billing.Domain.Order Order = null!; } }\n"
        + "namespace Shop.Catalog { public class Item { public Shop.Shared.Util Util = null!; } }\n"
        + "namespace Shop.Shared { public class Util { } }\n";

    private const string SetManifest =
        "version: 1\n"
        + "modules:\n"
        + "  Catalog: [\"Shop.Catalog.*\"]\n"
        + "layers:\n"
        + "  Web:\n"
        + "    namespaces: [\"Shop.Web\"]\n"
        + "sets:\n"
        + "  Legacy:\n"
        + "    allow: [\"T:Shop.Catalog.Special\"]\n"
        + "rules:\n"
        + "  - from: Web\n"
        + "    to: [Legacy]\n"
        + "    principle: p\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ModuleDiagram_ALayerOwnedByAModuleDrawsItsRuleEdgesOnTheModuleNodeAsync()
    {
        string mermaid = await ReportHarness.DiagramAsync(LayerManifest, LayerSource, module: null, Token);

        Assert.Contains("\n m_Billing --> l_Shared\n", mermaid, StringComparison.Ordinal);
        Assert.Contains("\n m_Billing --> m_Catalog\n", mermaid, StringComparison.Ordinal);
        Assert.Contains("\n m_Catalog --> l_Shared\n", mermaid, StringComparison.Ordinal);
        Assert.DoesNotContain("l_Billing", mermaid, StringComparison.Ordinal);
        Assert.DoesNotContain("m_Billing --> m_Billing", mermaid, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ModuleDiagram_AForbiddenUseBetweenTwoLayersOfTheSameModuleIsNotASelfEdgeAsync()
    {
        string mermaid = await ReportHarness.DiagramAsync(LayerManifest, LayerSource, module: null, Token);

        Assert.Contains("\n m_Billing -->|forbidden| m_Catalog\n linkStyle 3 stroke:red\n", mermaid, StringComparison.Ordinal);
        Assert.DoesNotContain("m_Billing -->|forbidden| m_Billing", mermaid, StringComparison.Ordinal);
        Assert.Equal(1, mermaid.Split("-->|forbidden|").Length - 1);
    }

    [Fact]
    public async Task ModuleSubgraph_ALayerOwnedByTheModuleDrawsItsRuleEdgesOnItsOwnNodeAndARuleToAnotherModuleIsKeptAsync()
    {
        string mermaid = await ReportHarness.DiagramAsync(LayerManifest, LayerSource, "Billing", Token);

        Assert.Contains("\n l_BillingInfra --> l_BillingDomain\n", mermaid, StringComparison.Ordinal);
        Assert.Contains("\n l_BillingInfra --> l_Shared\n", mermaid, StringComparison.Ordinal);
        Assert.Contains("\n l_BillingInfra --> m_Catalog\n", mermaid, StringComparison.Ordinal);
        Assert.DoesNotContain("m_Billing", mermaid, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ModuleSubgraph_AForbiddenUseBetweenTwoLayersOfTheModuleAndOneToAnotherModuleAreRedEdgesAsync()
    {
        string mermaid = await ReportHarness.DiagramAsync(LayerManifest, LayerSource, "Billing", Token);

        Assert.Contains("\n l_BillingDomain -->|forbidden| l_BillingInfra\n linkStyle 4 stroke:red\n", mermaid, StringComparison.Ordinal);
        Assert.Contains("\n l_BillingDomain -->|forbidden| m_Catalog\n linkStyle 5 stroke:red\n", mermaid, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ModuleDiagram_AUseThatOnlyATAllowEntryAllowsGetsNoRedEdgeAsync()
    {
        const string Source =
            "namespace Shop.Catalog { public class Special { } public class Item { } }\n"
            + "namespace Shop.Web { public class Page { public Shop.Catalog.Special Special = null!; } }\n";

        string mermaid = await ReportHarness.DiagramAsync(SetManifest, Source, module: null, Token);

        Assert.DoesNotContain("forbidden", mermaid, StringComparison.Ordinal);
        Assert.DoesNotContain("linkStyle", mermaid, StringComparison.Ordinal);
        Assert.DoesNotContain("Legacy", mermaid, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ModuleDiagram_AUseOfAnotherTypeOfTheSameNamespaceIsRedAsync()
    {
        const string Source =
            "namespace Shop.Catalog { public class Special { } public class Item { } }\n"
            + "namespace Shop.Web { public class Page { public Shop.Catalog.Special Special = null!; public Shop.Catalog.Item Item = null!; } }\n";

        string mermaid = await ReportHarness.DiagramAsync(SetManifest, Source, module: null, Token);

        Assert.Contains("\n l_Web -->|forbidden| m_Catalog\n linkStyle 0 stroke:red\n", mermaid, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ModuleDiagram_NodeIdsAreSanitizedAndANumericSuffixResolvesACollisionAsync()
    {
        const string Yaml =
            "version: 1\n"
            + "modules:\n"
            + "  A-B: [\"X.One.*\"]\n"
            + "  A_B: [\"X.Two.*\"]\n"
            + "rules:\n"
            + "  - from: A-B\n"
            + "    to: [A_B]\n"
            + "    principle: p\n";

        string mermaid = await ReportHarness.DiagramAsync(Yaml, "namespace X.One { public class O { } }\nnamespace X.Two { public class T { } }\n", module: null, Token);

        Assert.Equal(
            "flowchart LR\n m_A_B[\"A-B\"]\n m_A_B_2[\"A_B\"]\n m_A_B --> m_A_B_2\n",
            mermaid);
    }

    [Fact]
    public async Task Render_AnUnknownModuleIsReportedWithTheKnownNamesAsync()
    {
        DiagramRenderer.Result result = await ReportHarness.RenderDiagramAsync(LayerManifest, LayerSource, "Nope", Token);

        Assert.False(result.ModuleExists);
        Assert.Equal(["Billing", "Catalog"], result.KnownModules, StringComparer.Ordinal);
    }
}
