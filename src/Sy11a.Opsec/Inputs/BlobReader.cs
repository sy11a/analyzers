using Sy11a.Gate.GitProcess;

namespace Sy11a.Opsec.Inputs;

// The one batched reader of the run's blobs (R-003): one `cat-file --batch` process serves
// every blob of the scan, and the raw bytes come back undecoded (GitObjectBatch.
// ReadBlobBytesAsync), for the gate itself to judge text against binary (R-012). The caps
// are the scan's own: a blob over the per-blob cap or a run over the total cap is a refused
// read, fail closed - never a silent skip.
internal sealed class BlobReader(string repositoryRoot) : IDisposable
{
    private const long MaxBlobBytes = 64L * 1024 * 1024;

    private const long MaxTotalBytes = 4L * 1024 * 1024 * 1024;

    private GitObjectBatch? _batch;

    private bool _disposed;

    public async Task<ScannedBlob> ReadAsync(GitTreeEntry entry, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(entry);
        byte[] bytes = await Batch.ReadBlobBytesAsync(entry, ct).ConfigureAwait(false);
        return ScannedBlob.Of(entry.Path, bytes);
    }

    // The batched reads of the run, for the reads that decode themselves (the settings
    // file of the index, through the shared SettingsText decode): the same batched read
    // the scan makes, undecoded.
    internal GitObjectBatch Batch => _batch ??= new GitObjectBatch(repositoryRoot, MaxBlobBytes, MaxTotalBytes);

    public void Dispose()
    {
        _disposed = true;
        _batch?.Dispose();
    }
}
