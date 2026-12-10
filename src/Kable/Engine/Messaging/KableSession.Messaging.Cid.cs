namespace Kable.Engine;

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Observability;

public sealed partial class KableSession<TMessage>
{
    private ValueTask<TResponse> RequestCidAsync<TResponse>(TMessage request, string cid, TimeSpan timeout, CancellationToken ct) =>
        RequestCidCoreAsync<TResponse>(request, cid, numericCid: 0, isNumeric: false, timeout, ct);

    private ValueTask<TResponse> RequestNumericCidAsync<TResponse>(TMessage request, ulong numericCid, TimeSpan timeout, CancellationToken ct) =>
        RequestCidCoreAsync<TResponse>(request, cid: null, numericCid, isNumeric: true, timeout, ct);

#if NET6_0_OR_GREATER
    [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
#endif
    private async ValueTask<TResponse> RequestCidCoreAsync<TResponse>(
        TMessage request,
        string? cid,
        ulong numericCid,
        bool isNumeric,
        TimeSpan timeout,
        CancellationToken ct)
    {
        EnsureConnected();
        Messaging.FifoRequestSlot<TMessage>.ValidateTimeout(timeout);
        ct.ThrowIfCancellationRequested();

        long startTimestamp = _timeProvider.GetTimestamp();
        long startStopwatch = System.Diagnostics.Stopwatch.GetTimestamp();

        var reservation = isNumeric
            ? _responses.ReserveNumericCid(numericCid, timeout, ct)
            : _responses.ReserveCid(cid!, timeout, ct);
        var slot = reservation.Slot;
        bool trackSend = _observer != null;
        using CancellationTokenSource? timeoutCts = trackSend ? CreateRequestDeadline(timeout) : null;
        using CancellationTokenSource? linkedCts = timeoutCts != null
            ? CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token)
            : null;

        try
        {
            TMessage responseMsg = await SendAndAwaitCidAsync(request, slot, trackSend, linkedCts?.Token ?? ct).ConfigureAwait(false);

            var latency = _timeProvider.GetElapsedTime(startTimestamp);
            _healthTracker.RecordRttTicks(System.Diagnostics.Stopwatch.GetTimestamp() - startStopwatch);
            TraceRequestPacket(responseMsg, PacketDirection.Rx, CommTrafficContext.CurrentKind, "RESP_RX", latency);

            return ConvertResponse<TResponse>(responseMsg);
        }
        catch (Exception ex)
        {
            throw TranslateCidFailure(ex, request, timeout, slot, timeoutCts, ct);
        }
        finally
        {
            if (isNumeric) _responses.ReleaseNumericCid(numericCid, reservation);
            else _responses.ReleaseCid(cid!, reservation);
        }
    }

    private async ValueTask<TMessage> SendAndAwaitCidAsync(
        TMessage request,
        Messaging.CidRequestSlot<TMessage> slot,
        bool trackSend,
        CancellationToken effectiveToken)
    {
        var cmd = trackSend
            ? Outbound.OutboundCommand<TMessage>.Rent(request, isUrgent: false, effectiveToken, cancelSource: slot)
            : Outbound.OutboundCommand<TMessage>.RentFireAndForget(request, isUrgent: false, effectiveToken, slot, slot);

        try
        {
            await _outboundQueue.EnqueueNormalAsync(cmd, effectiveToken).ConfigureAwait(false);
        }
        catch
        {
            cmd.ReleaseUnqueued();
            throw;
        }

        if (trackSend)
        {
            await WaitWithCancellationAsync(cmd.CompletionTask, effectiveToken).ConfigureAwait(false);
            TraceRequestPacket(request, PacketDirection.Tx, CommTrafficContext.CurrentKind, "REQ_TX", TimeSpan.Zero);
        }

        return await slot.WaitAsync().ConfigureAwait(false);
    }

    private Exception TranslateCidFailure(
        Exception ex,
        TMessage request,
        TimeSpan timeout,
        Messaging.CidRequestSlot<TMessage> slot,
        CancellationTokenSource? timeoutCts,
        CancellationToken ct)
    {
        var outcome = slot.Outcome;
        if (outcome == Messaging.FifoSlotOutcome.TimedOut ||
            (ex is OperationCanceledException && timeoutCts?.IsCancellationRequested == true && !ct.IsCancellationRequested))
        {
            _healthTracker.RecordError(1);
            return TraceAndBuildTimeout(request, timeout);
        }

        if (outcome == Messaging.FifoSlotOutcome.CallerCanceled)
        {
            return ex is OperationCanceledException ? ex : new OperationCanceledException(ct);
        }

        if (ex is ChannelClosedException cce)
        {
            _healthTracker.RecordError(1);
            return new DeviceDisconnectedException("Hardware connection has been disconnected.", cce);
        }

        return ex;
    }
}
