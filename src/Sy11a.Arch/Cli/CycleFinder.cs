using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Sy11a.Analyzers.Architecture.Rules;

namespace Sy11a.Arch.Cli;

// Runs CycleDetector (the same Tarjan) and returns the cycles as strings
// formatted for the operator's message: "A → B → A" (U+2192, plan Step 5,
// Finding 5).
internal static class CycleFinder
{
    // The strongly connected components of size > 1, in the detector's order.
    // The Tarjan pass runs once per call; the caller derives both the
    // formatted cycles (Format) and the cycle edges from the result.
    public static IReadOnlyList<ImmutableArray<string>> Components(IReadOnlyList<EdgeUse> edges, ImmutableArray<string> sourceNamespaces)
    {
        ImmutableArray<(ImmutableArray<string> Namespaces, Location Location)> cycles = CycleDetector.Find([.. edges], sourceNamespaces);
        List<ImmutableArray<string>> components = [];
        foreach ((ImmutableArray<string> cycle, Location _) in cycles)
        {
            if (cycle.Length >= 2)
            {
                components.Add(cycle);
            }
        }

        return components;
    }

    // The components as "A \u2192 B \u2192 A" lines: the cycle repeats its first
    // namespace.
    public static IReadOnlyList<string> Format(IReadOnlyList<ImmutableArray<string>> components)
    {
        List<string> formatted = [];
        foreach (ImmutableArray<string> cycle in components)
        {
            List<string> parts = [.. cycle.Select(n => Display(n))];
            parts.Add(Display(cycle[0]));
            formatted.Add(string.Join(" \u2192 ", parts));
        }

        return formatted;
    }

    private static string Display(string ns) => string.IsNullOrEmpty(ns) ? "<global>" : ns;
}
