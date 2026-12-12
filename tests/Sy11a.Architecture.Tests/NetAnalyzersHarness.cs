using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Sy11a.Metrics;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// Runs the SDK's <c>CodeMetricsAnalyzer</c> (CA1501, CA1502, CA1505, CA1506) from disk on in-memory sources, and
/// reads the measured value out of each message. The analyzer needs the Roslyn of the SDK that runs the build (5.0), and
/// <c>Sy11a.Metrics</c> pins 4.8: so the analyzer runs in a load context of its own, with the SDK's Roslyn, in
/// <see cref="IsolatedRunner"/>, and only strings cross over.
/// </summary>
internal static class NetAnalyzersHarness
{
    public static readonly string[] RuleIds = SubjectCompilation.RuleIds;

    private static readonly string[] _symbolKinds = ["Assembly", "Namespace", "Type", "Method", "Field", "Event", "Property"];

    private static readonly Lazy<(AssemblyLoadContext Context, MethodInfo Run, MethodInfo Measure, string AnalyzerPath)> _isolated = new(() => LoadIsolated());

    private static (AssemblyLoadContext Context, MethodInfo Run, MethodInfo Measure, string AnalyzerPath) LoadIsolated()
    {
        string analyzerPath = Metadata("NetAnalyzersPath");
        RoslynLoadContext context = new(Metadata("RoslynDirectory"), Path.GetDirectoryName(typeof(NetAnalyzersHarness).Assembly.Location)!);
        Assembly copy = context.LoadFromAssemblyPath(typeof(NetAnalyzersHarness).Assembly.Location);
        Type runner = copy.GetType(typeof(IsolatedRunner).FullName!, throwOnError: true)!;
        return (context, runner.GetMethod(nameof(IsolatedRunner.RunAsync))!, runner.GetMethod(nameof(IsolatedRunner.Measure))!, analyzerPath);
    }

    /// <summary>
    /// What <c>Sy11a.Metrics</c> measures on the sources, computed in the load context of the SDK's Roslyn (the Roslyn the
    /// shipped analyzer runs on), as <c>key|name=value</c> lines for the rule's lowest threshold.
    /// </summary>
    public static string[] Measure(string[] sources, string ruleId)
    {
        (_, _, MethodInfo measure, _) = _isolated.Value;
        return (string[])measure.Invoke(null, [sources, ruleId, TestContext.Current.CancellationToken])!;
    }

    private static string Metadata(string key)
    {
        string? value = typeof(NetAnalyzersHarness).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value;
        return value ?? throw new InvalidOperationException($"The {key} assembly metadata has no value.");
    }

    public static Compilation Compile(params string[] sources)
        => SubjectCompilation.Create(sources, TestContext.Current.CancellationToken);

    /// <summary>
    /// What the SDK's analyzer reports on the sources: rule, location key, symbol name and measured value. Without a
    /// <paramref name="config"/> the default thresholds apply.
    /// </summary>
    public static async Task<Reported[]> RunAsync(string[] sources, string? config = null)
    {
        (_, MethodInfo run, _, string analyzerPath) = _isolated.Value;
        Task<string[]> task = (Task<string[]>)run.Invoke(null, [sources, config, analyzerPath, TestContext.Current.CancellationToken])!;
        string[] lines = await task;

        return
        [
            .. lines.Select(line => line.Split('\t')).Select(parts => new Reported(parts[0], parts[1], parts[2], int.Parse(parts[3], CultureInfo.InvariantCulture))),
        ];
    }

    /// <summary>
    /// A configuration that lowers every threshold so each rule reports every symbol kind it can.
    /// </summary>
    public static string EveryThresholdLowest()
    {
        List<string> lines = ["CA1501(Type): 0"];
        foreach (string kind in _symbolKinds)
        {
            lines.Add($"CA1502({kind}): 0");
            lines.Add($"CA1505({kind}): 101");
            lines.Add($"CA1506({kind}): 0");
        }

        return string.Join('\n', lines);
    }

    public static IEnumerable<CodeMetricData> Flatten(CodeMetricData data)
    {
        yield return data;
        foreach (CodeMetricData child in data.Children.SelectMany(child => Flatten(child)))
        {
            yield return child;
        }
    }

    public static CodeMetricData Find(CodeMetricData root, string name)
        => Flatten(root).Single(d => d.Symbol.Name == name && !d.Symbol.IsImplicitlyDeclared);

    public static string LocationKey(ISymbol symbol)
        => SubjectCompilation.LocationKey(symbol.Locations.FirstOrDefault(l => l.IsInSource) ?? Location.None);

    internal readonly record struct Reported(string RuleId, string LocationKey, string SymbolName, int Value);

    /// <summary>
    /// Takes Roslyn from the SDK's own directory, so NetAnalyzers sees the Roslyn it was built for.
    /// </summary>
    private sealed class RoslynLoadContext(string roslynDirectory, string testDirectory) : AssemblyLoadContext("sdk-roslyn")
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Sy11a.Metrics is loaded here too, so that it binds to the SDK's Roslyn and not to the 4.8 of the default context.
            string path = assemblyName.Name is "Sy11a.Metrics"
                ? Path.Combine(testDirectory, "Sy11a.Metrics.dll")
                : Path.Combine(roslynDirectory, assemblyName.Name + ".dll");
            return (assemblyName.Name!.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal) || assemblyName.Name is "Sy11a.Metrics") && File.Exists(path)
                ? LoadFromAssemblyPath(path)
                : null;
        }
    }
}
