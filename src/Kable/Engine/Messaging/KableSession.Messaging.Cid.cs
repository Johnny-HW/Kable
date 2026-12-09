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
        CancellationTokenSource? timeoutCts = null;
        CancellationTokenSource? linkedCts = null;

        try
        {
            TMessage responseMsg;
            if (!trackSend)
            {
                var cmd = Outbound.OutboundCommand<TMessage>.RentFireAndForget(
                    request,
                    isUrgent: false,
                    ct,
                    slot,
                    slot);

                try
                {
                    await _outboundQueue.EnqueueNormalAsync(cmd, ct).ConfigureAwait(false);
                }
                catch
                {
                    cmd.ReleaseUnqueued();
                    throw;
                }

                responseMsg = await slot.WaitAsync().ConfigureAwait(false);
            }
            else
            {
                timeoutCts = CreateRequestDeadline(timeout);
                linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
                var effectiveToken = linkedCts.Token;

                var cmd = Outbound.OutboundCommand<TMessage>.Rent(
                    request,
                    isUrgent: false,
                    effectiveToken,
                    cancelSource: slot);

                try
                {
                    await _outboundQueue.EnqueueNormalAsync(cmd, effectiveToken).ConfigureAwait(false);
                }
                catch
                {
                    cmd.ReleaseUnqueued();
                    throw;
                }

                await WaitWithCancellationAsync(cmd.CompletionTask, effectiveToken).ConfigureAwait(false);
                TraceRequestPacket(request, PacketDirection.Tx, CommTrafficContext.CurrentKind, "REQ_TX", TimeSpan.Zero);

                responseMsg = await slot.WaitAsync().ConfigureAwait(false);
            }

            var latency = _timeProvider.GetElapsedTime(startTimestamp);
            _healthTracker.RecordRttTicks(System.Diagnostics.Stopwatch.GetTimestamp() - startStopwatch);
            TraceRequestPacket(responseMsg, PacketDirection.Rx, CommTrafficContext.CurrentKind, "RESP_RX", latency);

            return ConvertResponse<TResponse>(responseMsg);
        }
        catch (Exception ex)
        {
            var outcome = slot.Outcome;
            if (outcome == Messaging.FifoSlotOutcome.TimedOut ||
                (ex is OperationCanceledException && timeoutCts?.IsCancellationRequested == true && !ct.IsCancellationRequested))
            {
                _healthTracker.RecordError(1);
                throw TraceAndBuildTimeout(request, timeout);
            }

            if (outcome == Messaging.FifoSlotOutcome.CallerCanceled)
            {
                if (ex is OperationCanceledException) throw;
                throw new OperationCanceledException(ct);
            }

            if (ex is ChannelClosedException cce)
            {
                _healthTracker.RecordError(1);
                throw new DeviceDisconnectedException("Hardware connection has been disconnected.", cce);
            }

            throw;
        }
        finally
        {
            linkedCts?.Dispose();
            timeoutCts?.Dispose();
            if (isNumeric)
            {
                _responses.ReleaseNumericCid(numericCid, reservation);
            }
            else
            {
                _responses.ReleaseCid(cid!, reservation);
            }
        }
    }
}
