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
            using var timeoutCts = CreateRequestDeadline(timeout);
            CancellationTokenSource linkedCts;
            try
            {
                linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token, _lifecycle.SessionToken);
            }
            catch (ObjectDisposedException ex)
            {
                _healthTracker.RecordError(1);
                throw new DeviceDisconnectedException("Hardware connection has been disconnected.", ex);
            }

            using (linkedCts)
            {
                try
                {
                    await _responses.WaitForFifoAsync(linkedCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    _healthTracker.RecordError(1);
                    throw CreateTimeoutError(request, timeout);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    _healthTracker.RecordError(1);
                    throw new DeviceDisconnectedException("Hardware connection has been disconnected.");
                }
            }
        }

        bool sent = false;
        bool responseReceived = false;
        Messaging.FifoRequestSlot<TMessage>? slot = null;
        try
        {
            EnsureConnected();
            ct.ThrowIfCancellationRequested();

            bool trackSend = _observer != null;
            slot = _responses.BeginFifo(timeout, ct, abortAsyncOnCancel: trackSend);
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
                var cmd = Outbound.OutboundCommand<TMessage>.Rent(
                    request,
                    isUrgent: false,
                    ct,
                    cancelSource: slot);

                try
                {
                    await _outboundQueue.EnqueueNormalAsync(cmd, ct).ConfigureAwait(false);
                }
                catch
                {
                    cmd.ReleaseUnqueued();
                    throw;
                }

                await cmd.CompletionValueTask.ConfigureAwait(false);
                sent = true;

                TraceRequestPacket(request, PacketDirection.Tx, CommTrafficContext.CurrentKind, "REQ_TX", TimeSpan.Zero);

                responseMsg = await slot.WaitAsync().ConfigureAwait(false);
            }

            responseReceived = true;

            var latency = _timeProvider.GetElapsedTime(startTimestamp);
            _healthTracker.RecordRttTicks(System.Diagnostics.Stopwatch.GetTimestamp() - startStopwatch);
            TraceRequestPacket(responseMsg, PacketDirection.Rx, CommTrafficContext.CurrentKind, "RESP_RX", latency);

            return ConvertResponse<TResponse>(responseMsg);
        }
        catch (Exception ex)
        {
            var outcome = slot?.Outcome ?? Messaging.FifoSlotOutcome.Pending;
            if (outcome == Messaging.FifoSlotOutcome.TimedOut)
            {
                _healthTracker.RecordError(1);
                OnConnectionClosed();
                throw TraceAndBuildTimeout(request, timeout);
            }

            if (outcome == Messaging.FifoSlotOutcome.CallerCanceled || ex is OperationCanceledException)
            {
                OnConnectionClosed();
                if (ex is OperationCanceledException) throw;
                throw new OperationCanceledException(ct);
            }

            if (ex is ChannelClosedException cce)
            {
                _healthTracker.RecordError(1);
                throw new DeviceDisconnectedException("Hardware connection has been disconnected.", cce);
            }

            if (ex is ObjectDisposedException ode && !IsConnected)
            {
                _healthTracker.RecordError(1);
                throw new DeviceDisconnectedException("Session has been disposed.", ode);
            }

            System.Diagnostics.Debug.WriteLine($"[KableSession] FIFO request faulted: {ex.Message}");
            if ((sent || slot?.IsSent == true) && !responseReceived) OnConnectionClosed();
            throw;
        }
        finally
        {
            _responses.EndFifo();
        }
    }

    public async ValueTask SendUrgentAsync(TMessage urgentMessage)
    {
        EnsureConnected();
        var cmd = Outbound.OutboundCommand<TMessage>.Rent(urgentMessage, isUrgent: true);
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
