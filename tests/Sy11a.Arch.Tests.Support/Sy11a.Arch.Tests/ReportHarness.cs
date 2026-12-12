using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Cli;
using Sy11a.Gate;

namespace Sy11a.Arch.Tests;

/// <summary>
/// The report data of <c>sy11a-arch</c> computed on an in-memory solution: the same entry points the tool wires, without MSBuild.
/// </summary>
internal static class ReportHarness
{
    internal static CouplingReport NoCoupling { get; } = new([], 0, GitUnavailable: false, CutOff: 20, Trimmed: 0);

    public static async Task<(string Sections, IReadOnlyList<Finding> Findings)> FullAsync(
        string yaml,
        IReadOnlyList<ProjectSpec> specs,
        string couplingLog,
        CancellationToken cancellationToken)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(specs, cancellationToken);
        RulePassContext context = RulePassHarness.CreateContext(solution.Loaded, yaml, cancellationToken);
        UseCollection uses = UseCollector.Gather(solution.Loaded, cancellationToken);
        IReadOnlyList<Finding> findings = RulePassHarness.RunPasses(context);
        string sections = ReportSectionsBuilder.BuildFull(solution.Loaded, RulePassHarness.RepositoryRoot, context.Manifest.Modules, uses, context, couplingLog, [], notesHeadingAlreadyEmitted: false, cancellationToken);
        return (sections, findings);
    }

    public static async Task<string> DiagramAsync(string yaml, string source, string? module, CancellationToken cancellationToken)
    {
        DiagramRenderer.Result rendered = await RenderDiagramAsync(yaml, source, module, cancellationToken);
        Assert.True(rendered.ModuleExists);
        return rendered.Mermaid.ReplaceLineEndings("\n");
    }

    internal static async Task<DiagramRenderer.Result> RenderDiagramAsync(string yaml, string source, string? module, CancellationToken cancellationToken)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp(source), cancellationToken);
        ArchitectureManifest manifest = RulePassHarness.ParseManifest(yaml);
        UseCollection uses = UseCollector.Gather(solution.Loaded, cancellationToken);
        return module is null
            ? DiagramRenderer.RenderModuleDiagram(manifest, uses.Uses)
            : DiagramRenderer.RenderModuleSubgraph(manifest, module, uses.Uses);
    }

    internal static string RenderMetrics(UseBasedMetrics.Report report)
        => ArchReportSections.RenderFull(moduleDiagram: null, [], report, [], lcom4Trimmed: 0, NoCoupling, couplingGitUnavailable: false, notesHeadingAlreadyEmitted: false);
}
