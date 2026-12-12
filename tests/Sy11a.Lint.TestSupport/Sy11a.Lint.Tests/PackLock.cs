namespace Sy11a.Lint.Tests;

/// <summary>
/// The cross-process lock that serialises `dotnet pack` of Sy11a.Analyzers between the test assemblies that pack it
/// (the run-scoped PackFeed and the packed lint tool fixture). A named mutex blocks until its holder lets go: nothing polls. A mutex
/// belongs to the thread that took it, so a dedicated thread takes it and releases it on <see cref="Dispose"/>.
/// A named mutex cannot be waited on together with a cancellation handle: a cancelled caller stops waiting at once,
/// and the thread hands the mutex straight back when it gets it.
/// </summary>
public sealed class PackLock : IDisposable
{
    private const string MutexName = "sy11a-analyzers-pack";

    private readonly ManualResetEventSlim _release = new();
    private readonly Thread _holder;

    private PackLock(TaskCompletionSource acquired) =>
        _holder = new Thread(() => Hold(acquired)) { IsBackground = true, Name = "sy11a-pack-lock" };

    public static async Task<PackLock> AcquireAsync(CancellationToken cancellationToken)
    {
        TaskCompletionSource acquired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        PackLock packLock = new(acquired);
        packLock._holder.Start();
        try
        {
            await acquired.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            packLock._release.Set();
            throw;
        }

        return packLock;
    }

    public void Dispose()
    {
        _release.Set();
        _holder.Join();
        _release.Dispose();
    }

    private void Hold(TaskCompletionSource acquired)
    {
        try
        {
            using Mutex mutex = new(initiallyOwned: false, MutexName);
            try
            {
                _ = mutex.WaitOne();
            }
            catch (AbandonedMutexException)
            {
                // The previous holder's process died while holding it; the mutex is ours now.
            }

            _ = acquired.TrySetResult();
            _release.Wait(CancellationToken.None);
            mutex.ReleaseMutex();
        }
        catch (IOException ex)
        {
            _ = acquired.TrySetException(ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            _ = acquired.TrySetException(ex);
        }
        catch (WaitHandleCannotBeOpenedException ex)
        {
            _ = acquired.TrySetException(ex);
        }
    }
}
