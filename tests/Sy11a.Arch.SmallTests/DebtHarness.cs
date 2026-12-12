using Sy11a.Analyzers.Architecture.Manifest;
using Sy11a.Arch.Cli;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// Runs the measuring, merging and execution steps of <c>debt</c> (0004 R-066, R-067) on an in-memory solution, without MSBuild.
/// </summary>
internal static class DebtHarness
{
    public static MetricDebtEntry Entry(string project, string symbol, int? cyclomatic = null, int? maintainability = null, int? coupling = null, int? depth = null)
        => new(project, symbol, cyclomatic, maintainability, coupling, depth, default);

    /// <summary>
    /// A project whose class <c>App.Rules</c> has <c>Validate</c> (cyclomatic complexity 31), <c>Mid</c> (61, maintainability index 23),
    /// <c>Big</c> (101, maintainability index 11) and <c>Small</c> (4).
    /// </summary>
    public static ProjectSpec Rules(string project = "App")
    {
        string source = "namespace App { public static class Rules {\n"
            + Draft.Method("Validate", 30)
            + Draft.Method("Mid", 60)
            + Draft.Method("Big", 100)
            + Draft.Method("Small", 3)
            + "} }";
        return new ProjectSpec(project, IsTest: false, [new SourceFile("Rules.cs", source)]);
    }

    public static string Id(string method) => $"M:App.Rules.{method}(System.Int32)";

    public static DebtMergeOutcome Merge(InMemorySolution solution, IReadOnlyList<MetricDebtEntry> entries, CancellationToken cancellationToken)
    {
        Dictionary<string, LoadedProject> projects = [with(StringComparer.Ordinal)];
        Dictionary<string, LoadedSolution> solutions = [with(StringComparer.Ordinal)];
        Dictionary<string, List<MetricDebtEntry>> loadedEntries = [with(StringComparer.Ordinal)];
        List<MetricDebtEntry> notLoaded = [];
        foreach (LoadedProject project in solution.Loaded.Projects)
        {
            projects.Add(project.AssemblyName, project);
            solutions.Add(project.AssemblyName, solution.Loaded);
        }

        foreach (MetricDebtEntry entry in entries)
        {
            if (!projects.ContainsKey(entry.Project))
            {
                notLoaded.Add(entry);
                continue;
            }

            if (!loadedEntries.TryGetValue(entry.Project, out List<MetricDebtEntry>? list))
            {
                list = [];
                loadedEntries.Add(entry.Project, list);
            }

            list.Add(entry);
        }

        List<ProjectInputs> inputs = DebtProjectMeasurer.MeasureAll(projects, solutions, loadedEntries, cancellationToken);
        return DebtMerge.Merge(inputs, notLoaded);
    }

    public static async Task<DebtExecution> ExecuteAsync(IReadOnlyList<ProjectSpec> specs, IReadOnlyList<MetricDebtEntry> entries, bool addNew, CancellationToken cancellationToken)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(specs, cancellationToken);
        return DebtExecutionBuilder.Build(Merge(solution, entries, cancellationToken), addNew);
    }

    public static MetricDebtDraftEntry? Find(DebtExecution execution, string project, string symbol)
        => execution.Entries.SingleOrDefault(e => e.Project == project && e.Symbol == symbol);

    public static DebtReportRow Row(IReadOnlyList<DebtReportRow> rows, string symbol, string metric)
        => Assert.Single(rows, r => r.Symbol == symbol && r.Metric == metric);

    public static (Dictionary<string, LoadedProject> Projects, Dictionary<string, LoadedSolution> Solutions) Maps(InMemorySolution solution)
    {
        Dictionary<string, LoadedProject> projects = [with(StringComparer.Ordinal)];
        Dictionary<string, LoadedSolution> solutions = [with(StringComparer.Ordinal)];
        foreach (LoadedProject project in solution.Loaded.Projects)
        {
            projects.Add(project.AssemblyName, project);
            solutions.Add(project.AssemblyName, solution.Loaded);
        }

        return (projects, solutions);
    }
}
