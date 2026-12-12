namespace Sy11a.Deps.Tests;

/// <summary>
/// A read-only stream that makes up its bytes as they are read, so a test can send more than the download cap without ever
/// holding it in memory. <see cref="Produced"/> says how far the reader got.
/// </summary>
internal sealed class GeneratedStream : ReadOnlyStream
{
    private readonly long _length;

    private readonly byte _fill;

    public GeneratedStream(long length, byte fill)
    {
        _length = length;
        _fill = fill;
    }

    public long Produced { get; private set; }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        long remaining = _length - Produced;
        int count = (int)Math.Min(buffer.Length, remaining);
        buffer[..count].Fill(_fill);
        Produced += count;
        return count;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(Read(buffer.Span));
}
