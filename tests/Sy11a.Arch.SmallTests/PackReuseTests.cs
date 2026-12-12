using Sy11a.Arch.Pack;

namespace Sy11a.Arch.SmallTests;

/// <summary>
/// Section 3 of <c>pack</c>, "Reuse" (0005 R-002 item 3): the structural candidates of the touched types, between Debt and Metrics, sorted by score, cut with the rest.
/// <c>Circle</c> has four peers through <c>IShape</c>: <c>Alpha</c>, <c>Square</c> and <c>Zeta</c> with the same members (1.000; their files sort in the reverse order of their names) and <c>Tri</c> with half of them (0.500).
/// </summary>
public sealed class PackReuseTests
{
    private const int Budget = 2000;

    private const string Manifest =
        "version: 1\n"
        + "layers:\n"
        + "  Domain:\n"
        + "    namespaces: [\"App.Domain.*\"]\n"
        + "  Legacy:\n"
        + "    namespaces: [\"App.Legacy\"]\n"
        + "rules:\n"
        + "  - from: Domain\n"
        + "    to: [Legacy]\n"
        + "    principle: migration\n"
        + "    debt: true\n"
        + "    reason: \"old billing\"\n";

    private const string CirclePath = "App/Circle.cs";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Section(string text, string title)
    {
        string heading = "## " + title + "\n";
        int start = text.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, "no section " + title + " in:\n" + text);
        int next = text.IndexOf("\n## ", start + heading.Length - 1, StringComparison.Ordinal);
        return next < 0 ? text[start..] : text[start..(next + 1)];
    }

    // The project App: the IShape implementations, a lone class and a legacy namespace.
    private static ProjectSpec AppProject()
    {
        SourceFile[] files =
        [
            new("IShape.cs", Type("public interface IShape { double Area(); double Perimeter(); string Name(); }")),
            new("Circle.cs", Type("public class Circle : IShape { " + Area() + " public double Perimeter() { return 2; } public string Name() { return \"c\"; } }")),
            new("Square.cs", Type("public class Square : IShape { public double Area() { return 1; } public double Perimeter() { return 2; } public string Name() { return \"s\"; } }")),
            new("A1.cs", Type("public class Zeta : IShape { public double Area() { return 1; } public double Perimeter() { return 2; } public string Name() { return \"z\"; } }")),
            new("Z1.cs", Type("public class Alpha : IShape { public double Area() { return 1; } public double Perimeter() { return 2; } public string Name() { return \"a\"; } }")),
            new("Tri.cs", Type("public class Tri : IShape { public double Area() { return 1; } public double Perimeter() { return 2; } public string Extra() { return \"t\"; } }")),
            new("Lone.cs", Type("public class Lone { public void Solo() { } }")),
            new("Legacy.cs", "namespace App.Legacy { public class Old { } }\n"),
        ];
        return new ProjectSpec("App", IsTest: false, files);
    }

    private static string Type(string declaration) => "namespace App.Domain.Shapes { " + declaration + " }\n";

    // A method of cyclomatic complexity 12: the metrics watch line, so that section 4 has an item.
    private static string Area()
        => "public double Area() { bool x = true; " + string.Concat(Enumerable.Repeat("if (x) { } ", 11)) + "return 1; }";

    // The budget that keeps exactly the lines of the pack body (the header excluded) before the first one that starts with `prefix`.
    private static int CostBefore(string text, string prefix)
    {
        int cost = 0;
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                return cost;
            }

            cost += PackTokenCounter.EstimateTokens(line + "\n");
        }

        throw new InvalidOperationException("no line " + prefix + " in:\n" + text);
    }

    [Fact]
    public async Task Pack_ATouchedTypeWithPeersListsThemWithTheScoreToThreeDecimalsAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(Manifest, [AppProject()], Token);

        string text = await harness.PackAsync(Budget, Token, CirclePath);

        string reuse = Section(text, "Reuse");
        Assert.Contains("- Circle ~ Square (App/Square.cs): 1.000\n", reuse, StringComparison.Ordinal);
        Assert.Contains("- Circle ~ Tri (App/Tri.cs): 0.500\n", reuse, StringComparison.Ordinal);
        Assert.DoesNotContain("Lone", reuse, StringComparison.Ordinal);
        Assert.DoesNotContain("IShape", reuse, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pack_ReuseSitsBetweenDebtAndMetricsAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(Manifest, [AppProject()], Token);

        string text = await harness.PackAsync(Budget, Token, CirclePath);

        int debt = text.IndexOf("\n## Debt\n", StringComparison.Ordinal);
        int reuse = text.IndexOf("\n## Reuse\n", StringComparison.Ordinal);
        int metrics = text.IndexOf("\n## Metrics\n", StringComparison.Ordinal);
        Assert.True(debt >= 0 && reuse > debt && metrics > reuse, text);
    }

    [Fact]
    public async Task Pack_ReuseIsSortedByScoreDescendingThenByNameAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(Manifest, [AppProject()], Token);

        string text = await harness.PackAsync(Budget, Token, CirclePath);

        Assert.Equal(
            "## Reuse\n"
            + "- Circle ~ Alpha (App/Z1.cs): 1.000\n"
            + "- Circle ~ Square (App/Square.cs): 1.000\n"
            + "- Circle ~ Zeta (App/A1.cs): 1.000\n"
            + "- Circle ~ Tri (App/Tri.cs): 0.500\n",
            Section(text, "Reuse"));
    }

    [Fact]
    public async Task Pack_OfANamespaceHasNoReuseSectionAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(Manifest, [AppProject()], Token);

        string text = await harness.PackAsync(Budget, Token, "App.Domain.Shapes");

        Assert.DoesNotContain("## Reuse", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pack_TheCutOrderRunsThroughReuseBeforeMetricsAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(Manifest, [AppProject()], Token);
        string full = await harness.PackAsync(Budget, Token, CirclePath);
        Assert.DoesNotContain("## Cut", full, StringComparison.Ordinal);

        string withoutMetrics = await harness.PackAsync(CostBefore(full, "## Metrics"), Token, CirclePath);
        string withoutLastReuse = await harness.PackAsync(CostBefore(full, "- Circle ~ Tri"), Token, CirclePath);
        string nothing = await harness.PackAsync(1, Token, CirclePath);

        Assert.Contains("- Circle ~ Tri (App/Tri.cs): 0.500\n", withoutMetrics, StringComparison.Ordinal);
        Assert.StartsWith("## Cut\n- Metrics: 1 (", Section(withoutMetrics, "Cut"), StringComparison.Ordinal);

        Assert.DoesNotContain("- Circle ~ Tri", withoutLastReuse, StringComparison.Ordinal);
        Assert.Contains("- Circle ~ Zeta (App/A1.cs): 1.000\n", withoutLastReuse, StringComparison.Ordinal);
        Assert.StartsWith(
            "## Cut\n- Reuse: 1 (reuse/T:App.Domain.Shapes.Circle/T:App.Domain.Shapes.Tri)\n- Metrics: 1 (",
            Section(withoutLastReuse, "Cut"),
            StringComparison.Ordinal);

        Assert.DoesNotContain("## Reuse\n", nothing, StringComparison.Ordinal);
        string cut = Section(nothing, "Cut");
        string[] firstThree = ["Alpha", "Square", "Zeta"];
        string names = string.Join(", ", firstThree.Select(n => "reuse/T:App.Domain.Shapes.Circle/T:App.Domain.Shapes." + n));
        Assert.Contains("- Reuse: 4 (" + names + ", ...)\n", cut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pack_PrintsTheSameBytesTwiceWithReuseAsync()
    {
        using QueryHarness harness = await QueryHarness.CreateAsync(Manifest, [AppProject()], Token);

        string first = await harness.PackAsync(Budget, Token, CirclePath);
        string second = await harness.PackAsync(Budget, Token, CirclePath);

        Assert.Contains("## Reuse\n", first, StringComparison.Ordinal);
        Assert.Equal(first, second);
    }
}
