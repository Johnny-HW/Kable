namespace Kable.Engine;

using System;
using System.Threading.Tasks;

public sealed partial class KableSession<TMessage>
{
    public ValueTask StopAsync()
    {
        return new ValueTask(PerformCleanupAsync(reason: null));
    }

    private async Task PerformCleanupAsync(Exception? reason)
    {
        if (_lifecycle.IsCleanupCompletedOrDisposed)
        {
            await _lifecycle.CleanupTask.ConfigureAwait(false);
            return;
        }

        bool isFirstStopper = await _lifecycle.TryBeginCleanupAsync().ConfigureAwait(false);
        if (!isFirstStopper)
        {
            await _lifecycle.CleanupTask.ConfigureAwait(false);
            return;
        }

        try
        {
            await _lifecycle.WaitForInFlightStartAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            OnConnectionClosed(reason);

            await Lifecycle.SessionTeardownHelper.JoinTasksBoundedAsync(
                new[] { _readLoopTask, _outboundPumpTask, _deliveryTask, _heartbeatTask },
                TimeSpan.FromSeconds(2)).ConfigureAwait(false);

            _alarmSpool.Complete();

            Exception? workerException = null;
            try { await _alarmSpool.Completion.ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { workerException = ex; }

            Exception? contextException = await DisposeActiveContextAsync().ConfigureAwait(false);

            await _lifecycle.MarkStoppedAndPublishResultAsync(workerException ?? contextException ?? reason).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _lifecycle.PublishCleanupException(ex);
        }

        await _lifecycle.CleanupTask.ConfigureAwait(false);
    }

    private async ValueTask<Exception?> DisposeActiveContextAsync()
    {
        if (_context == null) return null;
        var ctx = _context;
        _context = null;
        try
        {
            await ctx.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ex;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        finally
        {
            if (_lifecycle.TryMarkDisposed())
            {
                Lifecycle.SessionTeardownHelper.DisposeQuietly(_responses, "Responses");
                Lifecycle.SessionTeardownHelper.DisposeQuietly(_outboundQueue, "OutboundQueue");
                Lifecycle.SessionTeardownHelper.DisposeQuietly(_lifecycle, "Lifecycle");
            }
        }
    }
}
