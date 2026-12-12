using Sy11a.Arch.Cli;

namespace Sy11a.Arch.Tests;

internal static class Draft
{
    /// <summary>
    /// A method named <paramref name="name"/> with <paramref name="ifs"/> <c>if</c>s: cyclomatic complexity <c>ifs + 1</c>.
    /// </summary>
    public static string Method(string name, int ifs)
    {
        System.Text.StringBuilder builder = new();
        _ = builder.Append("public static int ").Append(name).Append("(int x)\n{\n    int r = 0;\n");
        for (int i = 0; i < ifs; i++)
        {
            _ = builder.Append("    if (x == ").Append(i).Append(") { r++; }\n");
        }

        return builder.Append("    return r;\n}\n").ToString();
    }

    internal static async Task<DraftOutcome.Ok> OkAsync(InMemorySolution solution, CancellationToken cancellationToken)
    {
        DraftOutcome outcome = await InitDrafter.DraftAsync(solution.Loaded, profileMode: false, cancellationToken);
        return Assert.IsType<DraftOutcome.Ok>(outcome);
    }

    internal static async Task<DraftOutcome.Ok> OkAsync(string source, CancellationToken cancellationToken)
    {
        using InMemorySolution solution = await InMemorySolution.CreateAsync(InMemorySolution.SingleApp(source), cancellationToken);
        return await OkAsync(solution, cancellationToken);
    }

    internal static string[] LayerNames(InitDraft draft) => [.. draft.Layers.Select(l => l.Name)];

    internal static void AssertLayerNames(InitDraft draft, params string[] expected)
        => Assert.Equal(expected, LayerNames(draft), StringComparer.Ordinal);

    internal static MetricDebtDraftEntry Debt(string project, string symbol, int? cyclomatic = null, int? maintainability = null, int? coupling = null, int? depth = null)
        => new(project, symbol, cyclomatic, maintainability, coupling, depth);

    internal static RuleSpec RuleOf(InitDraft draft, string from) => Assert.Single(draft.Rules, r => r.From == from);
}
