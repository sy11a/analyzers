namespace Sy11a.Test.Cli;

// The `--tiers` filter of `check` (#1079): the tiers whose test projects
// RUN. The project SELECTION never changes — the filter is applied at the
// run step, after the selection — so the rules that read the selection
// (SYT-COMPLEX and the tier rules) stay exactly as they are.
//
// A null filter means every tier runs: the default, and a list that names
// every tier (such a run is the run without the flag, byte for byte).
internal sealed record TestTierFilter(IReadOnlyList<string> Tiers)
{
    // The tiers a test project may declare, in tier order.
    public static readonly IReadOnlyList<string> ValidTiers = ["small", "medium", "large"];

    // Parses the comma-separated list of `--tiers` (#1079). A null value
    // means every tier runs. A name that is not a tier, and a value that
    // names no tier at all, are usage refusals: the error names the valid
    // tiers.
    public static TestTierFilter? TryParse(string? value, out string? error)
    {
        error = null;
        if (value is null)
        {
            return null;
        }

        HashSet<string> named = [with(StringComparer.Ordinal)];
        foreach (string part in value.Split(',', StringSplitOptions.TrimEntries))
        {
            if (part.Length is 0)
            {
                continue;
            }

            if (!ValidTiers.Contains(part, StringComparer.Ordinal))
            {
                error = $"--tiers must name test tiers ({string.Join(", ", ValidTiers)}); got '{part}'";
                return null;
            }

            _ = named.Add(part);
        }

        // A value that names no tier is a usage refusal (#1079): an empty
        // list selects nothing, and a run of nothing is not a run.
        if (named.Count is 0)
        {
            error = $"--tiers must name test tiers ({string.Join(", ", ValidTiers)}); got '{value}'";
            return null;
        }

        // Every tier runs: the run is the run without the flag.
        if (named.Count == ValidTiers.Count)
        {
            return null;
        }

        List<string> tiers = [.. ValidTiers.Where(tier => named.Contains(tier))];
        return new TestTierFilter(tiers);
    }

    // Does a project of this tier run?
    public bool Runs(string tier) => Tiers.Contains(tier, StringComparer.Ordinal);

    // The names of the tiers that run, in tier order: "small, medium".
    public string Names => string.Join(", ", Tiers);
}
