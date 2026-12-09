namespace Kable.Engine.Streaming;

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

/// <summary>
/// Shared single-slot channel wait/drain helpers for <see cref="SessionStreamMultiplexer{TMessage}"/>.
/// </summary>
internal static class StreamChannelWaiter<TMessage>
{
    internal static void ThrowIfFaulted(ChannelReader<TMessage> reader)
    {
        if (!reader.Completion.IsFaulted) return;
        var ex = reader.Completion.Exception?.GetBaseException();
        if (ex != null) throw ex;
    }

    internal static bool TryStartCompletedWait(
        ChannelReader<TMessage> reader,
        bool completed,
        ref Task<bool>? pendingTask,
        CancellationToken token,
        out ValueTask<bool> completedValueTask)
    {
        completedValueTask = default;
        if (completed)
        {
            pendingTask = null;
            return false;
        }

        if (pendingTask != null && !pendingTask.IsCompleted) return false;

        var vt = reader.WaitToReadAsync(token);
        if (!vt.IsCompletedSuccessfully)
        {
            pendingTask = vt.AsTask();
            return false;
        }

        pendingTask = null;
        completedValueTask = vt;
        return true;
    }

    internal static async ValueTask CancelAndDrainAsync(
        CancellationTokenSource streamCts,
        Task<bool>? pendingAlarmTask,
        Task<bool>? pendingTelemTask)
    {
        try
        {
#if !NETSTANDARD2_0
            await streamCts.CancelAsync().ConfigureAwait(false);
#else
            streamCts.Cancel();
#endif
        }
        catch (ObjectDisposedException)
        {
            // Stream CTS already disposed during teardown.
        }

        await DrainPendingWaitTaskAsync(pendingAlarmTask, "alarm").ConfigureAwait(false);
        await DrainPendingWaitTaskAsync(pendingTelemTask, "telemetry").ConfigureAwait(false);
        streamCts.Dispose();
    }

    private static async ValueTask DrainPendingWaitTaskAsync(Task<bool>? pendingTask, string channelLabel)
    {
        if (pendingTask == null) return;
        if (!pendingTask.IsCompleted)
        {
            try
            {
                await pendingTask.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                System.Diagnostics.Debug.WriteLine($"[SessionStreamMultiplexer] Pending {channelLabel} task cancelled/faulted: {ex.Message}");
            }
        }
        else if (pendingTask.IsFaulted)
        {
            _ = pendingTask.Exception;
        }
    }
}
