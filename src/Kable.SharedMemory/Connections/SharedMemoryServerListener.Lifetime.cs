namespace Kable.SharedMemory.Connections;

public sealed partial class SharedMemoryServerListener
{
    public void Stop()
    {
        lock (_sync)
        {
            if (_stopRequested) return;
            _stopRequested = true;
            _stop.Cancel();
            _pending?.Dispose();
            _active?.Abort("Shared memory listener stopped.");
        }
    }

    public ValueTask DisposeAsync()
    {
        TaskCompletionSource<bool>? owner = null;
        Task disposal;
        lock (_sync)
        {
            if (_disposeTask == null)
            {
                owner = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _disposeTask = owner.Task;
            }
            disposal = _disposeTask;
        }
        if (owner != null) _ = DisposeCoreAsync(owner);
        return new ValueTask(disposal);
    }

    private async Task DisposeCoreAsync(TaskCompletionSource<bool> completion)
    {
        try
        {
            Stop();
            await _acceptGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_active != null) await _active.DisposeAsync().ConfigureAwait(false);
#if !NETSTANDARD2_0
                if (_pending != null) await _pending.DisposeAsync().ConfigureAwait(false);
#else
                _pending?.Dispose();
#endif
            }
            finally
            {
                _owner.Dispose();
                _stop.Dispose();
                _acceptGate.Release();
            }
            completion.TrySetResult(true);
        }
        catch (Exception error) { completion.TrySetException(error); }
    }
}
