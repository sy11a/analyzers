namespace Sy11a.Deps.Tests;

/// <summary>
/// A read-only stream that delivers a few bytes and then never ends: a server that sent its headers and stalled. The read
/// completes only when its token is cancelled.
/// </summary>
internal sealed class StalledStream : ReadOnlyStream
{
    private bool _sent;

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (!_sent)
        {
            _sent = true;
            buffer.Span[0] = (byte)'{';
            return 1;
        }

        await Task.Delay(Timeout.Infinite, cancellationToken);
        return 0;
    }
}
