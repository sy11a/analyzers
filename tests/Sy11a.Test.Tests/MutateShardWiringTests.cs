using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// #569: what `MutateCommand.RunSelectedAsync` does with `--shard` between the pair enumeration and the writer.
// Without `--shard` the writer must get exactly what it got before: every pair, and `FinishAsync`'s notes as they are
// (null when the run was not interrupted, see FinishPairsTests).
public sealed class MutateShardWiringTests
{
    private const string ProdX = "/repo/src/ProdX/ProdX.csproj";
    private const string ProdY = "/repo/src/ProdY/ProdY.csproj";

    private static readonly TestProject _a =
        new("A.Tests", "/repo/tests/A.Tests/A.Tests.csproj", "tests/A.Tests/A.Tests.csproj", "/x.dll", new TestTierLimit("small", 1, "1m"));

    private static readonly (TestProject Test, string ProductionPath)[] _pairs = [(_a, ProdY), (_a, ProdX)];

    [Fact]
    public void ApplyShard_WithoutShard_KeepsEveryPairInOrder_AndHasNoNotes()
    {
        (List<(TestProject Test, string ProductionPath)> kept, IReadOnlyList<string>? notes) = MutateCommand.ApplyShard(_pairs, shard: null);

        Assert.Equal(_pairs, kept);
        Assert.Null(notes);
    }

    [Fact]
    public void ApplyShard_WithShard_KeepsTheShardsPairs_AndHasItsNotes()
    {
        (List<(TestProject Test, string ProductionPath)> kept, IReadOnlyList<string>? notes) = MutateCommand.ApplyShard(_pairs, new MutateShard(1, 2));

        Assert.Equal([(_a, ProdX)], kept);
        Assert.Equal(
            [
                "shard 1/2: 1 of 2 pairs mutated; the other 1 belong to other shards, so this report is not full coverage",
                "other shard: A.Tests x ProdY.csproj",
            ],
            notes,
            StringComparer.Ordinal);
    }

    [Fact]
    public void CombineNotes_WithoutShardNotes_PassesFinishNotesThroughUnchanged()
    {
        IReadOnlyList<string> interrupted = ["interrupted: stopped by a signal after 1 of 2 pairs"];

        Assert.Null(MutateCommand.CombineNotes(shardNotes: null, notes: null));
        Assert.Same(interrupted, MutateCommand.CombineNotes(shardNotes: null, interrupted));
    }

    [Fact]
    public void CombineNotes_WithShardNotes_PutsThemBeforeFinishNotes()
    {
        IReadOnlyList<string> shardNotes = ["shard 1/2: head", "other shard: A.Tests x ProdY.csproj"];

        Assert.Same(shardNotes, MutateCommand.CombineNotes(shardNotes, notes: null));
        Assert.Equal(
            ["shard 1/2: head", "other shard: A.Tests x ProdY.csproj", "interrupted: stopped by a signal after 0 of 1 pairs"],
            MutateCommand.CombineNotes(shardNotes, ["interrupted: stopped by a signal after 0 of 1 pairs"]),
            StringComparer.Ordinal);
    }
}
