namespace Kable.Engine;

using System;
using Kable.Exceptions;
using Kable.Observability;

public sealed partial class KableSession<TMessage>
{
    /// <summary>Failure observed during automatic cleanup; StopAsync also reports the shared failure.</summary>
    public Exception? LastCleanupError => _lifecycle.LastCleanupError;

    private void OnConnectionClosed() => OnConnectionClosed(null);

    private void OnConnectionClosed(Exception? specificReason)
    {
        var ex = specificReason ?? new DeviceDisconnectedException("Hardware connection has been disconnected. (Fail-fast aborting all pending requests)");
        if (!_lifecycle.TryMarkDisconnected(ex)) return;

        _healthTracker.SetState(specificReason != null ? DeviceConnectionState.Faulted : DeviceConnectionState.Disconnected);
        _responses.FailAll(ex);
        _alarmChannel.Complete(ex);
        _delivery.Complete(ex);
        _outboundQueue.Complete(ex);
        _outboundQueue.DrainAll(ex);
        _lifecycle.CancelSession();

        try
        {
            _context?.Abort("Hardware connection has been disconnected.");
        }
        catch (Exception abortEx) when (abortEx is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"[KableSession] Context abort threw during disconnect: {abortEx.Message}");
        }

        QueueCleanup(specificReason is AlarmBufferOverflowException ? specificReason : null);
    }

    private void QueueCleanup(Exception? reason)
        => _lifecycle.QueueBackgroundCleanup(PerformCleanupAsync, reason);
}
