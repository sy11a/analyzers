using System.Globalization;
using Sy11a.Metrics;

namespace Sy11a.Architecture.Tests;

/// <summary>
/// The default thresholds of CA1501 (5), CA1502 (25), CA1505 (10), CA1506 (95 types, 40 members): a symbol exactly at the
/// threshold does not fire and one past it does. The <c>Sy11a.Metrics</c> values asserted here are the comparison the
/// SYA rules copy: CA1501 and CA1502 fire above the threshold (<c>value &gt; 5</c>, <c>value &gt; 25</c>), CA1505 below it
/// (<c>maintainability index &lt; 10</c>), and CA1506 on <c>CoupledNamedTypes.Count</c> above it (<c>&gt; 95</c> or <c>&gt; 40</c>).
/// </summary>
public sealed class BoundaryTests
{
    private const int MaxSearch = 400_000;

    private static CodeMetricData Measure(string source)
        => CodeMetricData.Compute(new MetricsContext(NetAnalyzersHarness.Compile(source), TestContext.Current.CancellationToken));

    private static async Task<bool> FiresAsync(string source, string ruleId, string symbolName)
    {
        // No CodeMetricsConfig.txt: the default thresholds apply.
        NetAnalyzersHarness.Reported[] diagnostics = await NetAnalyzersHarness.RunAsync([source]);
        return diagnostics.Any(d => d.RuleId == ruleId && d.SymbolName == symbolName);
    }

    private static string Repeat(string statement, int count) => string.Concat(Enumerable.Repeat(statement, count));

    private static string IfChain(int ifs)
        => $"public class C {{ public int M(int a) {{ int r = 0;\n{Repeat("if (a > 0) { r++; }\n", ifs)}return r; }} }}";

    private static string Statements(int count)
        => $"public class C {{ public int M(int a) {{\nint r = 0;\n{Repeat("r += a * 3 + 1;\n", count)}return r; }} }}";

    private static string Coupled(int fieldTypes, int parameterTypes)
    {
        string dependencies = string.Concat(Enumerable.Range(0, 130).Select(i => string.Create(CultureInfo.InvariantCulture, $"public class D{i} {{ }}\n")));
        string fields = string.Concat(Enumerable.Range(0, fieldTypes).Select(i => string.Create(CultureInfo.InvariantCulture, $"public Deps.D{i} F{i};\n")));
        string parameters = string.Join(", ", Enumerable.Range(0, parameterTypes).Select(i => string.Create(CultureInfo.InvariantCulture, $"Deps.D{i} p{i}")));
        return $"namespace Deps {{\n{dependencies}}}\npublic class T {{\n{fields}public void M({parameters}) {{ }}\n}}";
    }

    private static int MaintainabilityOfStatements(int count)
        => NetAnalyzersHarness.Find(Measure(Statements(count)), "M").MaintainabilityIndex;

    /// <summary>
    /// The fewest statements whose method has a maintainability index of at most <paramref name="index"/>.
    /// </summary>
    private static int FewestStatementsWithIndexAtMost(int index)
    {
        int high = 16;
        while (MaintainabilityOfStatements(high) > index)
        {
            high *= 2;
            Assert.True(high <= MaxSearch, "The maintainability index does not fall to the target.");
        }

        int low = high / 2;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (MaintainabilityOfStatements(middle) <= index)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low;
    }

    [Fact]
    public async Task Ca1501_FiresOnlyPastDepthFiveAsync()
    {
        string source = string.Join('\n', Enumerable.Range(0, 8).Select(i => i is 0 ? "public class L0 { }" : string.Create(CultureInfo.InvariantCulture, $"public class L{i} : L{i - 1} {{ }}")));
        CodeMetricData root = Measure(source);

        Assert.Equal(5, NetAnalyzersHarness.Find(root, "L5").DepthOfInheritance);
        Assert.Equal(6, NetAnalyzersHarness.Find(root, "L6").DepthOfInheritance);
        Assert.False(await FiresAsync(source, "CA1501", "L5"));
        Assert.True(await FiresAsync(source, "CA1501", "L6"));
        Assert.True(await FiresAsync(source, "CA1501", "L7"));
    }

    [Fact]
    public async Task Ca1502_FiresOnlyPastComplexityTwentyFiveAsync()
    {
        string at = IfChain(24);
        string past = IfChain(25);

        Assert.Equal(25, NetAnalyzersHarness.Find(Measure(at), "M").CyclomaticComplexity);
        Assert.Equal(26, NetAnalyzersHarness.Find(Measure(past), "M").CyclomaticComplexity);
        Assert.False(await FiresAsync(at, "CA1502", "M"));
        Assert.True(await FiresAsync(past, "CA1502", "M"));
    }

    [Fact]
    public async Task Ca1505_FiresOnlyBelowMaintainabilityIndexTenAsync()
    {
        string at = Statements(FewestStatementsWithIndexAtMost(10));
        string past = Statements(FewestStatementsWithIndexAtMost(9));

        Assert.Equal(10, NetAnalyzersHarness.Find(Measure(at), "M").MaintainabilityIndex);
        Assert.Equal(9, NetAnalyzersHarness.Find(Measure(past), "M").MaintainabilityIndex);
        Assert.False(await FiresAsync(at, "CA1505", "M"));
        Assert.True(await FiresAsync(past, "CA1505", "M"));
    }

    [Fact]
    public async Task Ca1506_FiresOnlyPastNinetyFiveCoupledTypesOnATypeAsync()
    {
        // Calibrate: how many coupled types one field adds, so the totals below are exact.
        int offset = NetAnalyzersHarness.Find(Measure(Coupled(1, 0)), "T").CoupledNamedTypes.Count - 1;
        int fields = 95 - offset;
        string at = Coupled(fields, 0);
        string past = Coupled(fields + 1, 0);

        Assert.Equal(95, NetAnalyzersHarness.Find(Measure(at), "T").CoupledNamedTypes.Count);
        Assert.Equal(96, NetAnalyzersHarness.Find(Measure(past), "T").CoupledNamedTypes.Count);
        Assert.False(await FiresAsync(at, "CA1506", "T"));
        Assert.True(await FiresAsync(past, "CA1506", "T"));
    }

    [Fact]
    public async Task Ca1506_FiresOnlyPastFortyCoupledTypesOnAMemberAsync()
    {
        int offset = NetAnalyzersHarness.Find(Measure(Coupled(0, 1)), "M").CoupledNamedTypes.Count - 1;
        int parameters = 40 - offset;
        string at = Coupled(0, parameters);
        string past = Coupled(0, parameters + 1);

        Assert.Equal(40, NetAnalyzersHarness.Find(Measure(at), "M").CoupledNamedTypes.Count);
        Assert.Equal(41, NetAnalyzersHarness.Find(Measure(past), "M").CoupledNamedTypes.Count);
        Assert.False(await FiresAsync(at, "CA1506", "M"));
        Assert.True(await FiresAsync(past, "CA1506", "M"));
    }
}
