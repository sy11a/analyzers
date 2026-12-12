using System.Collections.Immutable;
using Microsoft.CodeAnalysis.Text;
using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Analyzers.Architecture.Rules;
using Sy11a.Arch.Cli;
using Sy11a.Gate;
using Sy11a.Gate.Affected;

namespace Sy11a.Arch.Tests;

/// <summary>
/// Runs the rule passes that need no MSBuild (SYA1003, SYA1101, SYA1102, SYA1103) on an in-memory solution, the way <c>RulePasses</c> wires them.
/// SYA1001 and SYA1002 read the <c>ProjectReference</c> items through MSBuild evaluation, so they run through the tool (<c>CheckRulesTests</c>).
/// </summary>
internal static class RulePassHarness
{
    public const string RepositoryRoot = "/work";

    public const string ManifestPath = "/work/architecture.yaml";

    public static string Yaml(params string[] lines) => string.Join('\n', lines) + "\n";

    public static ProjectSpec Project(string name, string source, params string[] references)
        => new(name, IsTest: false, [new SourceFile(name + ".cs", source)], ProjectReferences: references);

    public static async Task<IReadOnlyList<Finding>> RunAsync(string yaml, IReadOnlyList<ProjectSpec> specs, CancellationToken cancellationToken)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(specs, cancellationToken);
        RulePassContext context = CreateContext(solution.Loaded, yaml, cancellationToken);
        return RunPasses(context);
    }

    public static ArchitectureManifest ParseManifest(string yaml)
    {
        ManifestParseResult parsed = ManifestParser.Parse(ManifestPath, SourceText.From(yaml));
        Assert.True(parsed.Success, string.Join("; ", parsed.Problems.Select(p => p.Message)));
        return parsed.Manifest!;
    }

    /// <summary>
    /// The context the passes see, with the engine's hits recorded by the use walk.
    /// </summary>
    internal static RulePassContext CreateContext(LoadedSolution loaded, string yaml, CancellationToken cancellationToken)
    {
        ArchitectureManifest manifest = ParseManifest(yaml);

        RuleEngine engine = new(manifest);
        (IReadOnlyList<ProjectData> projects, ImmutableArray<string> sourceNamespaces, IReadOnlyList<ProjectEdgeUse> cycleEdges) =
            SolutionUsesGatherer.Gather(loaded, engine, cancellationToken);

        // The three passes under test never read a project file; the reader owns an MSBuild collection, which this test process
        // cannot load (Sy11a.Arch takes Microsoft.Build from the SDK at run time), so no reader is built.
        IProjectEvaluation noReader = null!;
        return new RulePassContext(
            loaded,
            manifest,
            ManifestPath,
            RepositoryRoot,
            new ProjectGraph(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)),
            projects,
            sourceNamespaces,
            cycleEdges,
            engine,
            noReader);
    }

    /// <summary>
    /// The cycle edge uses the use walk recorded for <paramref name="yaml"/>, with each use's debt-only decision.
    /// </summary>
    internal static async Task<IReadOnlyList<ProjectEdgeUse>> CycleEdgesAsync(string yaml, IReadOnlyList<ProjectSpec> specs, CancellationToken cancellationToken)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(specs, cancellationToken);
        return CreateContext(solution.Loaded, yaml, cancellationToken).CycleEdges;
    }

    public static async Task<IReadOnlyList<Finding>> RunAsync(string yaml, IReadOnlyList<ProjectSpec> specs, bool skipDebtCovered, CancellationToken cancellationToken)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(specs, cancellationToken);
        return RunPasses(CreateContext(solution.Loaded, yaml, cancellationToken), skipDebtCovered);
    }

    internal static IReadOnlyList<Finding> RunPasses(RulePassContext context, bool skipDebtCovered = false)
    {
        List<Finding> findings = [];
        NamespaceCycleChecks.Run(context, findings, skipDebtCovered);
        ManifestNamesChecks.Run(context, findings);
        return findings;
    }
}
