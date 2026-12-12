using System.Runtime.InteropServices;
using Sy11a.Gate.GitProcess;

namespace Sy11a.Gate.Tests;

/// <summary>
/// The stdout of a run handed over where the bytes lie (#1282, m9; opus batch 92985711 minor 2): the take is the memory
/// of the collector's own buffer - no copy - cut to the output's own length however much room the buffer holds behind
/// it; it is single use (a second take throws instead of handing the same memory to a second owner), the single-use
/// flag lives in the buffer's owner and not in the run record, and a run without a buffer has nothing to take.
/// </summary>
public sealed class GitRunTakeOutputTests
{
    // A run of the core whose output is the first `length` bytes of `buffer`, as the pump hands them over.
    private static BoundedChildCore.ChildRun ChildRun(byte[] buffer, int length)
    {
        return new(0, buffer.AsMemory(0, length), ReadOnlyMemory<byte>.Empty, ErrorTruncated: false, Failure: null)
        {
            OutputBuffer = new BoundedChildCore.ChildRun.OutputBufferOwner(buffer),
        };
    }

    private static BoundedGit.GitRun GitRun(BoundedChildCore.ChildRun? child)
        => new(0, child?.Output ?? ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, errorTruncated: false, child);

    // The take is a view of the buffer itself - not of a copy - from its start, as long as the output, and the output.
    private static void AssertTheBufferItself(ReadOnlyMemory<byte> taken, byte[] buffer, byte[] output)
    {
        Assert.True(MemoryMarshal.TryGetArray(taken, out ArraySegment<byte> segment));
        Assert.Same(buffer, segment.Array);
        Assert.Equal((0, output.Length), (segment.Offset, segment.Count));
        Assert.Equal(output, taken.ToArray());
    }

    [Fact]
    public void TheTake_IsTheCollectorsOwnBuffer_CutToTheOutputsLength()
    {
        byte[] buffer = [(byte)'a', (byte)'b', (byte)'c', 0, 0, 0, 0, 0];
        BoundedChildCore.ChildRun child = ChildRun(buffer, 3);

        ReadOnlyMemory<byte> taken = child.TakeOutput();

        AssertTheBufferItself(taken, buffer, "abc"u8.ToArray());
    }

    [Fact]
    public void ASecondTake_Throws()
    {
        BoundedChildCore.ChildRun child = ChildRun([1, 2, 3], 3);
        _ = child.TakeOutput();

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => child.TakeOutput());

        Assert.Equal("the output buffer of the run was taken already", exception.Message);
    }

    // The flag of the take is the owner's, shared by every copy of the record: a copy made before the take cannot take
    // the buffer a second time, and the take changes neither copy's equality.
    [Fact]
    public void ACopyOfTheRun_SharesTheSingleTake_AndStaysEqual()
    {
        BoundedChildCore.ChildRun child = ChildRun([1, 2, 3, 0], 3);
        BoundedChildCore.ChildRun copy = child with { };

        _ = child.TakeOutput();

        Assert.Equal(copy, child);
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => copy.TakeOutput());
        Assert.Equal("the output buffer of the run was taken already", exception.Message);
    }

    [Fact]
    public void ARunWithoutABuffer_HasNothingToTake()
    {
        BoundedChildCore.ChildRun child = new(0, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, ErrorTruncated: false, Failure: null);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => child.TakeOutput());

        Assert.Equal("the run has no output buffer to take", exception.Message);
    }

    [Fact]
    public void AGitRun_HandsOverTheBufferOfItsChildRun_Once()
    {
        byte[] buffer = [(byte)'x', (byte)'y', 0, 0];
        BoundedGit.GitRun run = GitRun(ChildRun(buffer, 2));

        ReadOnlyMemory<byte> taken = run.TakeOutputMemory();

        AssertTheBufferItself(taken, buffer, "xy"u8.ToArray());
        _ = Assert.Throws<InvalidOperationException>(() => run.TakeOutputMemory());
    }

    [Fact]
    public void AGitRunWithoutAChildRun_HasNothingToTake()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => GitRun(child: null).TakeOutputMemory());

        Assert.Equal("the run has no output buffer to take", exception.Message);
    }
}
