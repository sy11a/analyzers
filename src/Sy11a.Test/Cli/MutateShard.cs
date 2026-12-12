using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Sy11a.Test.Cli;

// The `mutate --full --shard <i>/<n>` subset (#569, #437 operator decision
// 2026-10-20: the nightly rotates pairs). Pairs, not test projects, are the
// unit: the cost is per pair. The shard index of a pair is its position in
// the stable order (test project path, then production project path, both
// ordinal), so the partition does not depend on graph or file-system
// enumeration order; shard i keeps the pairs whose position mod n == i - 1.
// Across i = 1..n every pair lands in exactly one shard.
internal sealed record MutateShard(int Index, int Count)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Index}/{Count}");

    // `null`, empty, anything but `<digits>/<digits>` (no whitespace, no
    // sign), and an `Index` outside `1..Count` all return `false`; `Count`
    // must be at least 1 (a shard of zero keeps nothing and crashes the
    // loop; we want a clean error instead). The string split rejects
    // extra slashes; `int.TryParse` with `NumberStyles.None` rejects
    // whitespace, signs and explicit decimal points in one step.
    internal static bool TryParse(string? text, [NotNullWhen(true)] out MutateShard? shard)
    {
        if (text is null || text.Length is 0)
        {
            shard = null;
            return false;
        }

        string[] parts = text.Split('/');
        if (parts.Length is not 2)
        {
            shard = null;
            return false;
        }

        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int count))
        {
            shard = null;
            return false;
        }

        if (count < 1 || index < 1 || index > count)
        {
            shard = null;
            return false;
        }

        shard = new MutateShard(index, count);
        return true;
    }

    // Internal for its unit test (the test asserts input-order preservation in both lists and
    // the partition by ordinal test-project-path / production-path position).
    internal (List<(TestProject Test, string ProductionPath)> Kept, List<(TestProject Test, string ProductionPath)> Skipped) Split(
        IReadOnlyList<(TestProject Test, string ProductionPath)> pairs)
    {
        // The shard index of a pair is its 0-based position in the
        // ordinal-sorted (test-project-path, production-path) order
        // (the comment above). Sort the indices into that order, then
        // invert into a `position[i]` array so a single pass over the
        // input can bucket each pair by `position[i] % Count`. Keying
        // a dictionary on the pair tuple would throw on a duplicate
        // pair and rely on `TestProject`'s record equality, which is
        // not guaranteed structural.
        int[] order = [.. Enumerable.Range(0, pairs.Count)
            .OrderBy(i => pairs[i].Test.ProjectPath, StringComparer.Ordinal)
            .ThenBy(i => pairs[i].ProductionPath, StringComparer.Ordinal),
        ];

        int[] position = new int[pairs.Count];
        for (int k = 0; k < order.Length; k++)
        {
            position[order[k]] = k;
        }

        int keeperRemainder = Index - 1;
        List<(TestProject Test, string ProductionPath)> kept = [];
        List<(TestProject Test, string ProductionPath)> skipped = [];
        for (int i = 0; i < pairs.Count; i++)
        {
            if (position[i] % Count == keeperRemainder)
            {
                kept.Add(pairs[i]);
            }
            else
            {
                skipped.Add(pairs[i]);
            }
        }

        return (kept, skipped);
    }

    // Internal for its unit test (the test pattern-matches the head line and the per-skipped-pair lines
    // against the expected summary / naming).
    internal IReadOnlyList<string> Notes(
        IReadOnlyList<(TestProject Test, string ProductionPath)> kept,
        IReadOnlyList<(TestProject Test, string ProductionPath)> skipped)
    {
        List<string> notes = [];
        notes.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"shard {this}: {kept.Count} of {kept.Count + skipped.Count} pairs mutated; the other {skipped.Count} belong to other shards, so this report is not full coverage"));
        foreach ((TestProject Test, string ProductionPath) pair in skipped)
        {
            notes.Add($"other shard: {pair.Test.Name} x {Path.GetFileName(pair.ProductionPath)}");
        }
        return notes;
    }
}
