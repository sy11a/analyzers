using System.Collections.Concurrent;
using System.Globalization;

namespace Sy11a.Gate.Tests;

/// <summary>
/// #1368 C4a: the bounded fan-out of the lint's signature verifies and the deps scan's head reads. The items run at once,
/// never more than the degree; the answers come back in the items' order; a failure (an item's exception or the caller's
/// cancellation) cancels the items still running and awaits every one of them before it is rethrown. The rows meet at
/// TaskCompletionSources, never at a sleep: a fan-out that ran the items one after the other never reaches the meeting, so
/// every wait is time-boxed and the time-box is the failure.
/// </summary>
public sealed class OrderedFanOutTests
{
    // The time-box of a row: a working fan-out ends its waits at once, a broken one waits until the box cancels it.
    private static readonly TimeSpan _box = TimeSpan.FromSeconds(30);

    private static CancellationTokenSource TimeBox()
    {
        CancellationTokenSource box = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        box.CancelAfter(_box);
        return box;
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task FourItemsAtDegreeFour_AllRunAtOnceAsync()
    {
        using CancellationTokenSource box = TimeBox();
        const int Count = 4;
        TaskCompletionSource allIn = Signal();
        int arrived = 0;
        int[] items = [0, 1, 2, 3];

        // Each item waits until all four are in: a serial run waits in the first item until the time-box ends it.
        int[] results = await OrderedFanOut.RunAsync(
            items,
            Count,
            async (item, token) =>
            {
                if (Interlocked.Increment(ref arrived) == Count)
                {
                    _ = allIn.TrySetResult();
                }

                await allIn.Task.WaitAsync(token);
                return item * 10;
            },
            box.Token);

        int[] expected = [0, 10, 20, 30];
        Assert.Equal(expected, results);
    }

    [Fact]
    public async Task TenItemsAtDegreeThree_NeverMoreThanThreeRunAtOnceAsync()
    {
        using CancellationTokenSource box = TimeBox();
        const int Degree = 3;
        TaskCompletionSource full = Signal();
        int running = 0;
        int peak = 0;
        int[] items = [.. Enumerable.Range(0, 10)];

        // The first items hold until three are running at once, so the peak reaches the degree; an unbounded fan-out
        // lets every item in before the first one leaves.
        int[] results = await OrderedFanOut.RunAsync(
            items,
            Degree,
            async (item, token) =>
            {
                int now = Interlocked.Increment(ref running);
                RaisePeak(ref peak, now);
                if (now == Degree)
                {
                    _ = full.TrySetResult();
                }

                await full.Task.WaitAsync(token);
                await Task.Yield();
                _ = Interlocked.Decrement(ref running);
                return item;
            },
            box.Token);

        Assert.Equal(Degree, Volatile.Read(ref peak));
        Assert.Equal(items, results);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ADegreeBelowOne_IsRefusedBeforeAnyWorkAsync(int degree)
    {
        using CancellationTokenSource box = TimeBox();
        bool ran = false;
        int[] items = [1];

        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await OrderedFanOut.RunAsync(
            items,
            degree,
            (item, _) =>
            {
                ran = true;
                return Task.FromResult(item);
            },
            box.Token));

        Assert.False(ran);
    }

    [Fact]
    public async Task ItemsThatFinishInReverseOrder_AnswerInTheItemsOrderAsync()
    {
        using CancellationTokenSource box = TimeBox();
        const int Count = 4;
        TaskCompletionSource[] mayFinish = [.. Enumerable.Range(0, Count).Select(_ => Signal())];
        ConcurrentQueue<int> finished = new();
        int[] items = [0, 1, 2, 3];

        // The last item finishes first and lets the one before it finish: the finishing order is 3, 2, 1, 0.
        mayFinish[Count - 1].SetResult();
        string[] results = await OrderedFanOut.RunAsync(
            items,
            Count,
            async (item, token) =>
            {
                await mayFinish[item].Task.WaitAsync(token);
                finished.Enqueue(item);
                if (item > 0)
                {
                    _ = mayFinish[item - 1].TrySetResult();
                }

                return "answer " + item.ToString(CultureInfo.InvariantCulture);
            },
            box.Token);

        int[] finishingOrder = [3, 2, 1, 0];
        string[] expected = ["answer 0", "answer 1", "answer 2", "answer 3"];
        Assert.Equal(finishingOrder, finished);
        Assert.Equal(expected, results);
    }

    // The failure is item 0's exception or the caller's cancellation, once items 1-3 are running; items 1-3 wait on their
    // token alone. The call ends with that failure, every item's token cancelled, and every item's finally run: no item
    // outlives the call.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFailure_CancelsTheOtherItemsAndAwaitsThemBeforeItIsRethrownAsync(bool itemThrows)
    {
        using CancellationTokenSource box = TimeBox();
        const int Count = 4;
        TaskCompletionSource othersIn = Signal();
        int arrived = 0;
        bool[] ended = new bool[Count];
        CancellationToken[] tokens = new CancellationToken[Count];
        InvalidOperationException boom = new("item 0 failed");
        int[] items = [0, 1, 2, 3];
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(box.Token);

        Task<int[]> run = OrderedFanOut.RunAsync(
            items,
            Count,
            async (item, token) =>
            {
                tokens[item] = token;
                if (item is 0 && itemThrows)
                {
                    await othersIn.Task.WaitAsync(box.Token);
                    throw boom;
                }

                try
                {
                    if (item > 0 && Interlocked.Increment(ref arrived) == Count - 1)
                    {
                        _ = othersIn.TrySetResult();
                    }

                    // Never answered: only the token ends the wait.
                    await Signal().Task.WaitAsync(token);
                    return item;
                }
                finally
                {
                    Volatile.Write(ref ended[item], true);
                }
            },
            caller.Token);
        if (!itemThrows)
        {
            await othersIn.Task.WaitAsync(box.Token);
            await caller.CancelAsync();
        }

        Exception thrown = await Assert.ThrowsAnyAsync<Exception>(async () => await run.WaitAsync(box.Token));

        if (itemThrows)
        {
            Assert.Same(boom, thrown);
        }
        else
        {
            _ = Assert.IsType<OperationCanceledException>(thrown, exactMatch: false);
        }

        Assert.All(ended[1..], e => Assert.True(e));
        Assert.All(tokens, t => Assert.True(t.IsCancellationRequested));
    }

    private static void RaisePeak(ref int peak, int now)
    {
        int seen = Volatile.Read(ref peak);
        while (now > seen)
        {
            int previous = Interlocked.CompareExchange(ref peak, now, seen);
            if (previous == seen)
            {
                return;
            }

            seen = previous;
        }
    }
}
