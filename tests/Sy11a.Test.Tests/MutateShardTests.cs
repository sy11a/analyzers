using Sy11a.Test.Cli;

namespace Sy11a.Test.Tests;

// #569: `mutate --full --shard <i>/<n>`. The parse, the partition of the test/production pairs into shards, and the
// report notes of one shard.
public sealed class MutateShardTests
{
    private const string ProdX = "/repo/src/ProdX/ProdX.csproj";
    private const string ProdY = "/repo/src/ProdY/ProdY.csproj";
    private const string ProdZ = "/repo/src/ProdZ/ProdZ.csproj";

    private static readonly TestProject _a = Project("A.Tests");
    private static readonly TestProject _b = Project("B.Tests");
    private static readonly TestProject _c = Project("C.Tests");

    private static readonly string[] _pairSetNames =
        ["empty", "one", "one test, three productions", "three tests, six pairs", "two tests, five pairs"];

    public static TheoryData<string, int> PairSetsAndShardCounts()
    {
        TheoryData<string, int> data = [];
        foreach (string set in _pairSetNames)
        {
            foreach (int count in (int[])[1, 2, 3, 7])
            {
                data.Add(set, count);
            }
        }

        return data;
    }

    // Every set is in an enumeration order that is not the sorted one, and three of them have test projects with
    // several production pairs.
    private static (TestProject Test, string ProductionPath)[] PairSet(string name)
    {
        return name switch
        {
            "one" => [(_b, ProdY)],
            "one test, three productions" => [(_a, ProdZ), (_a, ProdX), (_a, ProdY)],
            "three tests, six pairs" => [(_c, ProdX), (_a, ProdY), (_b, ProdZ), (_a, ProdX), (_c, ProdZ), (_b, ProdX)],
            "two tests, five pairs" => [(_b, ProdX), (_a, ProdZ), (_b, ProdY), (_a, ProdX), (_a, ProdY)],
            _ => [],
        };
    }

    private static TestProject Project(string name) =>
        new(name, $"/repo/tests/{name}/{name}.csproj", $"tests/{name}/{name}.csproj", "/x.dll", new TestTierLimit("small", 1, "1m"));

    private static List<string> Keys(IEnumerable<(TestProject Test, string ProductionPath)> pairs) =>
        [.. pairs.Select(static p => $"{p.Test.Name} x {Path.GetFileName(p.ProductionPath)}")];

    public static TheoryData<string, int, int> ValidShards { get; } = new()
    {
        { "1/1", 1, 1 },
        { "1/3", 1, 3 },
        { "3/3", 3, 3 },
        { "2/10", 2, 10 },
    };

    public static TheoryData<string> InvalidShards =>
        [string.Empty, "x", "0/3", "4/3", "1/0", "1/3/5", "-1/3", " 1/3", "1 /3", "+1/3", "1.0/3"];

    [Theory]
    [MemberData(nameof(ValidShards))]
    public void TryParse_IndexSlashCount_IsTheShard(string text, int index, int count)
    {
        bool parsed = MutateShard.TryParse(text, out MutateShard? shard);

        Assert.Equal((true, new MutateShard(index, count), text), (parsed, shard, shard?.ToString()));
    }

    [Theory]
    [MemberData(nameof(InvalidShards))]
    public void TryParse_AnythingElse_IsRejected(string text)
    {
        bool parsed = MutateShard.TryParse(text, out MutateShard? shard);

        Assert.Equal<(bool, MutateShard?)>((false, null), (parsed, shard));
    }

    [Fact]
    public void TryParse_Null_IsRejected()
    {
        Assert.False(MutateShard.TryParse(null, out MutateShard? shard));
        Assert.Null(shard);
    }

    [Theory]
    [MemberData(nameof(PairSetsAndShardCounts))]
    public void Split_AcrossAllShards_KeepsEveryPairExactlyOnce(string set, int count)
    {
        (TestProject Test, string ProductionPath)[] pairs = PairSet(set);
        List<string> keptAcrossShards = [];

        for (int index = 1; index <= count; index++)
        {
            (List<(TestProject Test, string ProductionPath)> kept, List<(TestProject Test, string ProductionPath)> skipped) =
                new MutateShard(index, count).Split(pairs);

            Assert.Equal(pairs.Length, kept.Count + skipped.Count);
            keptAcrossShards.AddRange(Keys(kept));
        }

        Assert.Equal(Keys(pairs).Order(StringComparer.Ordinal), keptAcrossShards.Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(PairSetsAndShardCounts))]
    public void Split_ReorderedInput_KeepsTheSamePairs_InTheInputOrder(string set, int count)
    {
        (TestProject Test, string ProductionPath)[] pairs = PairSet(set);
        (TestProject Test, string ProductionPath)[][] orders =
        [
            [.. pairs.AsEnumerable().Reverse()],
            [.. pairs.Where(static (_, i) => i % 2 is 1), .. pairs.Where(static (_, i) => i % 2 is 0)],
        ];

        for (int index = 1; index <= count; index++)
        {
            MutateShard shard = new(index, count);
            HashSet<string> expectedKept = [with(global::System.StringComparer.Ordinal), .. Keys(shard.Split(pairs).Kept)];

            foreach ((TestProject Test, string ProductionPath)[] reordered in orders)
            {
                (List<(TestProject Test, string ProductionPath)> kept, List<(TestProject Test, string ProductionPath)> skipped) = shard.Split(reordered);

                List<string> input = Keys(reordered);
                Assert.Equal([.. input.Where(k => expectedKept.Contains(k))], Keys(kept));
                Assert.Equal([.. input.Where(k => !expectedKept.Contains(k))], Keys(skipped));
            }
        }
    }

    // The sorted order is A x ProdX, A x ProdY, A x ProdZ, B x ProdX, B x ProdY; shard 2/3 keeps positions 1 and 4.
    [Fact]
    public void Split_KeepsThePairsWhosePositionInTheSortedOrderModCountIsIndexMinusOne()
    {
        (List<(TestProject Test, string ProductionPath)> kept, List<(TestProject Test, string ProductionPath)> skipped) =
            new MutateShard(2, 3).Split(PairSet("two tests, five pairs"));

        Assert.Equal(["B.Tests x ProdY.csproj", "A.Tests x ProdY.csproj"], Keys(kept));
        Assert.Equal(["B.Tests x ProdX.csproj", "A.Tests x ProdZ.csproj", "A.Tests x ProdX.csproj"], Keys(skipped));
    }

    // The first note is a contract: the nightly script greps `^shard \d+/\d+:`.
    [Fact]
    public void Notes_SayWhichShardAndHowMuchIsCovered_ThenNameEverySkippedPair()
    {
        Assert.Equal(
            [
                "shard 2/3: 2 of 5 pairs mutated; the other 3 belong to other shards, so this report is not full coverage",
                "other shard: B.Tests x ProdX.csproj",
                "other shard: A.Tests x ProdZ.csproj",
                "other shard: A.Tests x ProdX.csproj",
            ],
            NotesOf(new MutateShard(2, 3), "two tests, five pairs"),
            StringComparer.Ordinal);
    }

    [Fact]
    public void Notes_OneShard_IsTheHeadLineAlone()
    {
        Assert.Equal(
            ["shard 1/1: 3 of 3 pairs mutated; the other 0 belong to other shards, so this report is not full coverage"],
            NotesOf(new MutateShard(1, 1), "one test, three productions"),
            StringComparer.Ordinal);
    }

    private static IReadOnlyList<string> NotesOf(MutateShard shard, string set)
    {
        (List<(TestProject Test, string ProductionPath)> kept, List<(TestProject Test, string ProductionPath)> skipped) = shard.Split(PairSet(set));
        return shard.Notes(kept, skipped);
    }
}
