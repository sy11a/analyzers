namespace Sy11a.Arch.Tests;

/// <summary>
/// <c>pack</c> and <c>diagram</c> on a module that owns layers (0005 R-002 item 1): the owned layers' edges, collapsed to the module, without duplicate lines.
/// </summary>
public sealed class ArchModuleLayersPackTests
{
    private const string Manifest =
        "version: 1\n"
        + "modules:\n"
        + "  Billing: [\"Billing.*\"]\n"
        + "layers:\n"
        + "  BillingDomain:\n"
        + "    namespaces: [\"Billing.BillingDomain\"]\n"
        + "  BillingApp:\n"
        + "    namespaces: [\"Billing.BillingApp\"]\n"
        + "  Shared:\n"
        + "    namespaces: [\"Shared\"]\n"
        + "  Legacy:\n"
        + "    namespaces: [\"Legacy\"]\n"
        + "rules:\n"
        + "  - from: BillingApp\n"
        + "    to: [BillingDomain, Shared]\n"
        + "    principle: layering\n"
        + "  - from: BillingDomain\n"
        + "    to: [Shared]\n"
        + "    principle: layering\n"
        + "  - from: BillingDomain\n"
        + "    to: [Legacy]\n"
        + "    principle: migration\n"
        + "    debt: true\n"
        + "    reason: \"old\"\n";

    // Manifest plus a rule whose `from` is the module, and a layer that has a rule to its own module.
    private const string ModuleRuleManifest =
        Manifest
        + "  - from: Billing\n"
        + "    to: [Legacy]\n"
        + "    principle: modrule\n"
        + "  - from: BillingDomain\n"
        + "    to: [Billing]\n"
        + "    principle: ownmodule\n";

    private const string Source =
        "namespace Billing.BillingDomain { public class Invoice { } }\n"
        + "namespace Billing.BillingApp { public class Service { } }\n"
        + "namespace Billing.Misc { public class Stray { } }\n"
        + "namespace Shared { public class Util { } }\n"
        + "namespace Legacy { public class Old { } }\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string DiagramLines(string output)
        => string.Join('\n', output.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("- diagram:", StringComparison.Ordinal)));

    [Fact]
    public async Task Pack_OfAFileInAnOwnedLayerShowsThatLayersEdgesInTheDiagramAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, Manifest, Source);
        _ = directory.WriteFile("App/Domain.cs", "namespace Billing.BillingDomain { public class Other { } }\n");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/Domain.cs", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        Assert.Equal("- diagram: Billing -.-> Legacy\n- diagram: Billing -> Shared", DiagramLines(run.Output));
    }

    [Fact]
    public async Task Pack_OfAModuleNamespaceInNoOwnedLayerListsWhatTheCodeNowListsAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, Manifest, Source);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "Billing.Misc", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        // Billing.Misc is in the module but in none of its layers: no owned layer's edge is listed.
        Assert.EndsWith("## Rules\n- diagram: (no edges between the touched layers)\n", run.Output.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pack_HasNoDuplicateDiagramLinesWhenTwoOwnedLayersReachTheSameTargetAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, Manifest, Source);
        _ = directory.WriteFile(
            "App/Both.cs",
            "namespace Billing.BillingDomain { public class Other { } }\nnamespace Billing.BillingApp { public class Other { } }\n");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/Both.cs", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        string[] lines = DiagramLines(run.Output).Split('\n');
        Assert.Equal(lines.Length, lines.Distinct(StringComparer.Ordinal).Count());
        _ = Assert.Single(lines, line => line.EndsWith("Shared", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Pack_OfAFileInAnOwnedLayerShowsARuleWhoseFromIsTheModuleAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, ModuleRuleManifest, Source);
        _ = directory.WriteFile("App/Domain.cs", "namespace Billing.BillingDomain { public class Other { } }\n");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/Domain.cs", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        string output = run.Output.ReplaceLineEndings("\n");
        Assert.Contains("\n- Billing -> [L:Legacy] [modrule]\n", output, StringComparison.Ordinal);
        Assert.Equal("- diagram: Billing -.-> Legacy\n- diagram: Billing -> Legacy\n- diagram: Billing -> Shared", DiagramLines(output));
    }

    [Fact]
    public async Task Pack_HasNoSelfEdgeLineForTwoLayersOfOneModuleOrALayerToItsOwnModuleAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, ModuleRuleManifest, Source);
        _ = directory.WriteFile(
            "App/Both.cs",
            "namespace Billing.BillingDomain { public class Other { } }\nnamespace Billing.BillingApp { public class Other { } }\n");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/Both.cs", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        string output = run.Output.ReplaceLineEndings("\n");
        // BillingApp -> BillingDomain (two layers of Billing) and BillingDomain -> Billing are rules; neither is a diagram line.
        Assert.Contains("\n- BillingApp -> [L:BillingDomain, L:Shared] [layering]\n", output, StringComparison.Ordinal);
        Assert.Contains("\n- BillingDomain -> [M:Billing] [ownmodule]\n", output, StringComparison.Ordinal);
        Assert.Equal("- diagram: Billing -.-> Legacy\n- diagram: Billing -> Legacy\n- diagram: Billing -> Shared", DiagramLines(output));
    }

    [Fact]
    public async Task Pack_SortsTheDiagramLinesOrdinallyByWhatIsDisplayedAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, ModuleRuleManifest, Source);
        _ = directory.WriteFile("App/Domain.cs", "namespace Billing.BillingDomain { public class Other { } }\n");

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "pack", "App/Domain.cs", "--target", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        string[] lines = DiagramLines(run.Output).Split('\n');
        Assert.True(lines.Length > 1, run.Output);
        Assert.Equal([.. lines.Order(StringComparer.Ordinal)], lines);
    }

    [Fact]
    public async Task Diagram_OfAModuleThatOwnsLayersHasNoDuplicateEdgeLinesAsync()
    {
        using TempDirectory directory = new();
        string solution = ReportFixtures.SingleProject(directory, Manifest, Source);

        CommandRun run = await ArchTool.RunAsync(directory.Path, Token, "diagram", solution);

        Assert.True(run.ExitCode is 0, run.Describe());
        const string Expected =
            "flowchart LR\n"
            + " m_Billing[\"Billing\"]\n"
            + " l_Shared[\"Shared\"]\n"
            + " l_Legacy[\"Legacy\"]\n"
            + " m_Billing -.->|debt| l_Legacy\n"
            + " m_Billing --> l_Shared\n";
        Assert.Equal(Expected, run.Output.ReplaceLineEndings("\n"));
    }
}
