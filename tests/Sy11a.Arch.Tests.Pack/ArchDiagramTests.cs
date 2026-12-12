namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>sy11a-arch diagram</c> through the tool (0004 R-055, R-057): a Mermaid flowchart on stdout, no file, exit 2 when it cannot be drawn.
/// </summary>
public sealed class ArchDiagramTests
{
    // Billing and Catalog are modules; Core and Web are free layers. Core uses Billing, which no rule allows; Billing.Sub uses Billing (no self-edge).
    // The rule from Billing to Billing, the set Std and the N: target are not drawn.
    private const string Manifest =
        "version: 1\n"
        + "modules:\n"
        + "  Billing: [\"Shop.Billing.*\"]\n"
        + "  Catalog: [\"Shop.Catalog.*\"]\n"
        + "layers:\n"
        + "  Core:\n"
        + "    namespaces: [\"Shop.Core\"]\n"
        + "  Web:\n"
        + "    namespaces: [\"Shop.Web\"]\n"
        + "sets:\n"
        + "  Std:\n"
        + "    allow: [\"N:System\"]\n"
        + "rules:\n"
        + "  - from: Web\n"
        + "    to: [Billing, Catalog, Std]\n"
        + "    principle: p\n"
        + "  - from: Billing\n"
        + "    to: [Billing, Core, \"N:System\"]\n"
        + "    principle: p\n"
        + "  - from: Catalog\n"
        + "    to: [Core]\n"
        + "    principle: p\n"
        + "    debt: true\n"
        + "    reason: \"legacy\"\n";

    private const string Source =
        "namespace Shop.Core { public class Hub { public Shop.Billing.Invoice Bad = null!; } }\n"
        + "namespace Shop.Billing { public class Invoice { public Shop.Core.Hub Hub = null!; } }\n"
        + "namespace Shop.Billing.Sub { public class Line { public Shop.Billing.Invoice Invoice = null!; } }\n"
        + "namespace Shop.Catalog { public class Item { public Shop.Core.Hub Hub = null!; } }\n"
        + "namespace Shop.Web { public class Page { public Shop.Billing.Invoice Invoice = null!; public Shop.Catalog.Item Item = null!; } }\n";

    private const string Expected =
        "flowchart LR\n"
        + " m_Billing[\"Billing\"]\n"
        + " m_Catalog[\"Catalog\"]\n"
        + " l_Core[\"Core\"]\n"
        + " l_Web[\"Web\"]\n"
        + " l_Web --> m_Billing\n"
        + " l_Web --> m_Catalog\n"
        + " m_Billing --> l_Core\n"
        + " m_Catalog -.->|debt| l_Core\n"
        + " l_Core -->|forbidden| m_Billing\n"
        + " linkStyle 4 stroke:red\n";

    // The layers of Billing live in the module; BillingDomain uses what no rule allows it to use.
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

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Diagram_DrawsTheModulesTheFreeLayersTheAllowedTheDebtAndTheForbiddenEdgesAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, Manifest, Source);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "diagram", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(Expected, run.Output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Diagram_PrintsTheSameTextTwiceAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, Manifest, Source);

        CommandRun first = await ArchTool.RunAsync(directory.Path, Token, "diagram", solution);
        CommandRun second = await ArchTool.RunAsync(directory.Path, Token, "diagram", solution);

        Assert.True(first.ExitCode is 0 && second.ExitCode is 0, first.Describe() + second.Describe());
        Assert.Equal(first.Output, second.Output);
    }

    [Fact]
    public async Task Diagram_WritesNoFileAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, Manifest, Source);
        IReadOnlyList<string> before = ReportFixtures.Listing(directory);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "diagram", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal(before, ReportFixtures.Listing(directory));
        Assert.DoesNotContain(ReportFixtures.Listing(directory), path => path.StartsWith("artifacts", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Diagram_WithAModuleDrawsItsLayersAsNodesAndTheEdgesBetweenThemAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, LayerManifest, LayerSource);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "diagram", "--module", "Billing", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        const string Subgraph =
            "flowchart LR\n"
            + " subgraph \"Billing\"\n"
            + "  l_BillingDomain[\"BillingDomain\"]\n"
            + "  l_BillingInfra[\"BillingInfra\"]\n"
            + " end\n"
            + " m_Catalog[\"Catalog\"]\n"
            + " l_Shared[\"Shared\"]\n"
            + " l_BillingInfra --> l_BillingDomain\n"
            + " l_BillingInfra --> l_Shared\n"
            + " l_BillingInfra --> m_Catalog\n"
            + " m_Catalog --> l_Shared\n"
            + " l_BillingDomain -->|forbidden| l_BillingInfra\n"
            + " linkStyle 4 stroke:red\n"
            + " l_BillingDomain -->|forbidden| m_Catalog\n"
            + " linkStyle 5 stroke:red\n";
        Assert.Equal(Subgraph, run.Output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Diagram_AnUnknownModuleIsExitTwoNamingTheKnownOnesAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, Manifest, Source);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "diagram", "--module", "Nope", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("Nope", run.Error, StringComparison.Ordinal);
        Assert.Contains("Billing", run.Error, StringComparison.Ordinal);
        Assert.Contains("Catalog", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }

    [Fact]
    public async Task Diagram_AMissingManifestIsExitTwoAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, Manifest, Source);
        File.Delete(directory.Combine("architecture.yaml"));

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "diagram", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-MANIFEST", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }

    [Fact]
    public async Task Diagram_APolicyVersionOtherThanTheToolsIsExitTwoAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, Manifest, Source);
        _ = directory.WriteFile("Directory.Build.props", "<Project>\n  <PropertyGroup>\n    <Sy11aAnalyzersVersion>0.0.1-other</Sy11aAnalyzersVersion>\n  </PropertyGroup>\n</Project>\n");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "diagram", solution);

        Assert.True(run.ExitCode is 2, run.Describe());
        Assert.Contains("SY-POLICYVERSION", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
    }
}
