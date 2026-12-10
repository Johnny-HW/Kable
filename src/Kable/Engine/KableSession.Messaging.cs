namespace Kable.Engine;

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;
using Kable.Observability;

public sealed partial class KableSession<TMessage>
{
    private readonly Messaging.ResponseRouter<TMessage> _responses;
    private readonly Outbound.OutboundQueue<TMessage> _outboundQueue = new(5000);

    private void EnsureConnected()
    {
        if (State != SessionLifecycleState.Running || !_lifecycle.IsConnectedFlag || _context == null)
        {
            throw new DeviceDisconnectedException(State == SessionLifecycleState.Created
                ? "Connection is not open. Call StartAsync() first."
                : "Session is disconnected or closing. Dispose this session and create a new session.");
        }
    }

    public async ValueTask SendAsync(TMessage message, CancellationToken ct = default)
    {
        EnsureConnected();
        var cmd = Outbound.OutboundCommand<TMessage>.CreateUnpooled(message, isUrgent: false, ct);
        try
        {
            try
            {
                await _outboundQueue.EnqueueNormalAsync(cmd, ct).ConfigureAwait(false);
            }
            catch
            {
                cmd.ReleaseUnqueued();
                throw;
            }
            await WaitWithCancellationAsync(cmd.CompletionTask, ct).ConfigureAwait(false);
        }
        catch (ChannelClosedException cce)
        {
            throw new DeviceDisconnectedException("Hardware connection has been disconnected.", cce);
        }

        _observer?.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Tx, TrafficKind.AperiodicCommand,
            "SEND", ReadOnlyMemory<byte>.Empty, message?.ToString(), TimeSpan.Zero, LogLevel.Debug));
    }

    public ValueTask<TResponse> RequestAsync<TResponse>(TMessage request, TimeSpan timeout, CancellationToken ct = default)
    {
        if (IsConnected && _codec.SupportsCorrelationId)
        {
            if (_responses.TryExtractNumericKey(request, out ulong numericCid))
            {
                return RequestNumericCidAsync<TResponse>(request, numericCid, timeout, ct);
            }

            string? cid = _codec.ExtractCorrelationId(request);
            if (!string.IsNullOrEmpty(cid))
            {
                return RequestCidAsync<TResponse>(request, cid!, timeout, ct);
            }
        }

        return RequestFifoAsync<TResponse>(request, timeout, ct);
    }

#if NET6_0_OR_GREATER
    [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
#endif
    private async ValueTask<TResponse> RequestFifoAsync<TResponse>(TMessage request, TimeSpan timeout, CancellationToken ct)
    {
        EnsureConnected();
        Messaging.FifoRequestSlot<TMessage>.ValidateTimeout(timeout);
        ct.ThrowIfCancellationRequested();

        long startTimestamp = _timeProvider.GetTimestamp();
        long startStopwatch = System.Diagnostics.Stopwatch.GetTimestamp();

        if (!_responses.TryAcquireFifoFast())
        {
            await WaitForFifoSlotAsync(request, timeout, ct).ConfigureAwait(false);
        }

        bool responseReceived = false;
        Messaging.FifoRequestSlot<TMessage>? slot = null;
        try
        {
            EnsureConnected();
            ct.ThrowIfCancellationRequested();

            bool trackSend = _observer != null;
            slot = _responses.BeginFifo(timeout, ct, abortAsyncOnCancel: trackSend);
            TMessage responseMsg = await SendAndAwaitFifoSlotAsync(request, slot, trackSend, ct).ConfigureAwait(false);
            responseReceived = true;

            var latency = _timeProvider.GetElapsedTime(startTimestamp);
            _healthTracker.RecordRttTicks(System.Diagnostics.Stopwatch.GetTimestamp() - startStopwatch);
            TraceRequestPacket(responseMsg, PacketDirection.Rx, CommTrafficContext.CurrentKind, "RESP_RX", latency);

            return ConvertResponse<TResponse>(responseMsg);
        }
        catch (Exception ex)
        {
            throw TranslateFifoFailure(ex, request, timeout, slot, slot?.IsSent == true, responseReceived, ct);
        }
        finally
        {
            _responses.EndFifo();
        }
    }

    private async ValueTask WaitForFifoSlotAsync(TMessage request, TimeSpan timeout, CancellationToken ct)
    {
        using var timeoutCts = CreateRequestDeadline(timeout);
        using CancellationTokenSource? linkedCts = ct.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token)
            : null;
        try
        {
            await _responses.WaitForFifoAsync(linkedCts?.Token ?? timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            _healthTracker.RecordError(1);
            throw CreateTimeoutError(request, timeout);
        }
        catch (DeviceDisconnectedException)
        {
            _healthTracker.RecordError(1);
            throw;
        }
    }

    private async ValueTask<TMessage> SendAndAwaitFifoSlotAsync(
        TMessage request,
        Messaging.FifoRequestSlot<TMessage> slot,
        bool trackSend,
        CancellationToken ct)
    {
        var cmd = trackSend
            ? Outbound.OutboundCommand<TMessage>.Rent(request, isUrgent: false, ct, cancelSource: slot)
            : Outbound.OutboundCommand<TMessage>.RentFireAndForget(request, isUrgent: false, ct, slot, slot);

        try
        {
            await _outboundQueue.EnqueueNormalAsync(cmd, ct).ConfigureAwait(false);
        }
        catch
        {
            cmd.ReleaseUnqueued();
            throw;
        }

        if (trackSend)
        {
            await cmd.CompletionValueTask.ConfigureAwait(false);
            slot.MarkSent();
            TraceRequestPacket(request, PacketDirection.Tx, CommTrafficContext.CurrentKind, "REQ_TX", TimeSpan.Zero);
        }

        return await slot.WaitAsync().ConfigureAwait(false);
    }

    private Exception TranslateFifoFailure(
        Exception ex,
        TMessage request,
        TimeSpan timeout,
        Messaging.FifoRequestSlot<TMessage>? slot,
        bool wasSent,
        bool responseReceived,
        CancellationToken ct)
    {
        var outcome = slot?.Outcome ?? Messaging.FifoSlotOutcome.Pending;
        if (outcome == Messaging.FifoSlotOutcome.TimedOut)
        {
            _healthTracker.RecordError(1);
            OnConnectionClosed();
            return TraceAndBuildTimeout(request, timeout);
        }

        if (outcome == Messaging.FifoSlotOutcome.CallerCanceled || ex is OperationCanceledException)
        {
            OnConnectionClosed();
            return ex is OperationCanceledException ? ex : new OperationCanceledException(ct);
        }

        if (ex is ChannelClosedException cce)
        {
            _healthTracker.RecordError(1);
            return new DeviceDisconnectedException("Hardware connection has been disconnected.", cce);
        }

        if (ex is ObjectDisposedException ode && !IsConnected)
        {
            _healthTracker.RecordError(1);
            return new DeviceDisconnectedException("Session has been disposed.", ode);
        }

        System.Diagnostics.Debug.WriteLine($"[KableSession] FIFO request faulted: {ex.Message}");
        if (wasSent && !responseReceived) OnConnectionClosed();
        return ex;
    }

    public async ValueTask SendUrgentAsync(TMessage urgentMessage)
    {
        EnsureConnected();
        var cmd = Outbound.OutboundCommand<TMessage>.Rent(urgentMessage, isUrgent: true, CancellationToken.None);
        if (!_outboundQueue.TryEnqueueUrgent(cmd))
        {
            cmd.ReleaseUnqueued();
            throw new DeviceDisconnectedException("Failed to enqueue urgent command; hardware connection is terminating.");
        }

        try
        {
            await cmd.CompletionValueTask.ConfigureAwait(false);
        }
        catch (ChannelClosedException cce)
        {
            throw new DeviceDisconnectedException("Hardware connection has been disconnected.", cce);
        }

        _observer?.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Tx, TrafficKind.AperiodicCommand,
            "URGENT_OOB", ReadOnlyMemory<byte>.Empty, urgentMessage?.ToString(), TimeSpan.Zero, LogLevel.Critical));
    }

    private DeviceTimeoutException TraceAndBuildTimeout(TMessage request, TimeSpan timeout)
    {
        var timeoutError = CreateTimeoutError(request, timeout);
        try
        {
            _observer?.OnPacketTrace(new PacketTraceRecord(
                DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
                "DEVICE_TIMEOUT", ReadOnlyMemory<byte>.Empty,
                $"Command '{timeoutError.Command}' timed out after {timeout.TotalMilliseconds}ms.",
                timeout, LogLevel.Warning));
        }
        catch (Exception traceError)
        {
            timeoutError.Data["TraceException"] = traceError;
        }
        return timeoutError;
    }

    private static TResponse ConvertResponse<TResponse>(TMessage responseMsg)
    {
        if (responseMsg is TResponse typedResp)
        {
            return typedResp;
        }

        if (typeof(TResponse) == typeof(string))
        {
            return (TResponse)(object)(responseMsg?.ToString() ?? string.Empty);
        }

        throw new InvalidCastException($"Cannot cast response of type '{typeof(TMessage).Name}' to requested '{typeof(TResponse).Name}'.");
    }
}
