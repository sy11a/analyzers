using Sy11a.Lint.EndToEndTests;
using Xunit.Sdk;

namespace Sy11a.Lint.SmallTests;

// #1051: the packed-tool fixture's repack loop, without a real pack.
public sealed class ConsistentPackTests
{
    private sealed class FakeAttempts(int matchesOnAttempt) : IPackAttempts
    {
        public int Packs { get; private set; }

        public int Resets { get; private set; }

        public CancellationToken SeenToken { get; private set; }

        public Task PackAndInstallAsync(CancellationToken cancellationToken)
        {
            Packs++;
            SeenToken = cancellationToken;
            return Task.CompletedTask;
        }

        public List<string> FindMismatches()
            => Packs >= matchesOnAttempt ? [] : ["a.dll embedded X installed Y", "b.dll embedded P installed (missing)"];

        public void Reset() => Resets++;
    }

    [Fact]
    public async Task RunAsync_WhenTheFirstAttemptMatches_PacksOnceAndNeverResetsAsync()
    {
        FakeAttempts steps = new(matchesOnAttempt: 1);

        await ConsistentPack.RunAsync(4, steps, TestContext.Current.CancellationToken);

        Assert.Equal(1, steps.Packs);
        Assert.Equal(0, steps.Resets);
    }

    [Fact]
    public async Task RunAsync_WhenTheThirdAttemptMatches_PacksThreeTimesAndResetsTwiceAsync()
    {
        FakeAttempts steps = new(matchesOnAttempt: 3);

        await ConsistentPack.RunAsync(4, steps, TestContext.Current.CancellationToken);

        Assert.Equal(3, steps.Packs);
        Assert.Equal(2, steps.Resets);
    }

    [Fact]
    public async Task RunAsync_WhenEveryAttemptMismatches_FailsNamingTheFilesAfterThreeResetsAsync()
    {
        FakeAttempts steps = new(matchesOnAttempt: int.MaxValue);

        FailException failure = await Assert.ThrowsAsync<FailException>(
            async () => await ConsistentPack.RunAsync(4, steps, TestContext.Current.CancellationToken));

        Assert.Equal(4, steps.Packs);
        Assert.Equal(3, steps.Resets);
        Assert.Contains("4 pack attempts", failure.Message, StringComparison.Ordinal);
        Assert.Contains("a.dll embedded X installed Y; b.dll embedded P installed (missing)", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_PassesTheTokenToThePackAsync()
    {
        using CancellationTokenSource source = new();
        FakeAttempts steps = new(matchesOnAttempt: 1);

        await ConsistentPack.RunAsync(1, steps, source.Token);

        Assert.Equal(source.Token, steps.SeenToken);
    }
}
