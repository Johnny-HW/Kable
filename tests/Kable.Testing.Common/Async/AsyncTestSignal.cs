namespace Common.Testing.Async;

/// <summary>
/// Deterministic <see cref="TaskCompletionSource"/> synchronization signal for async unit tests.
/// </summary>
public sealed class AsyncTestSignal
{
    private readonly TaskCompletionSource _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Whether the signal has completed.</summary>
    public bool IsSet => _tcs.Task.IsCompleted;

    /// <summary>Marks the signal as completed.</summary>
    public void Set() => _tcs.TrySetResult();

    /// <summary>Attempts to mark the signal as completed.</summary>
    public bool TrySet() => _tcs.TrySetResult();

    /// <summary>Faults the signal with <paramref name="exception"/>.</summary>
    public void SetException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        _tcs.TrySetException(exception);
    }

    /// <summary>Waits for the signal to complete or the cancellation token to trigger.</summary>
    public Task WaitAsync(CancellationToken cancellationToken = default)
        => _tcs.Task.WaitAsync(cancellationToken);

    /// <summary>Waits for the signal to complete within <paramref name="timeout"/>.</summary>
    public Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
        => _tcs.Task.WaitAsync(timeout, cancellationToken);
}

/// <summary>
/// Deterministic typed <see cref="TaskCompletionSource{TResult}"/> signal for async unit tests.
/// </summary>
public sealed class AsyncTestSignal<T>
{
    private readonly TaskCompletionSource<T> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Whether the signal has completed.</summary>
    public bool IsSet => _tcs.Task.IsCompleted;

    /// <summary>Completes the signal with <paramref name="value"/>.</summary>
    public bool TrySetResult(T value) => _tcs.TrySetResult(value);

    /// <summary>Faults the signal with <paramref name="exception"/>.</summary>
    public bool TrySetException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return _tcs.TrySetException(exception);
    }

    /// <summary>Waits for the typed signal result.</summary>
    public Task<T> WaitAsync(CancellationToken cancellationToken = default)
        => _tcs.Task.WaitAsync(cancellationToken);

    /// <summary>Waits for the typed signal result within <paramref name="timeout"/>.</summary>
    public Task<T> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
        => _tcs.Task.WaitAsync(timeout, cancellationToken);
}
