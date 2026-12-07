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
        if (State != SessionLifecycleState.Running || Volatile.Read(ref _isConnected) == 0 || _context == null)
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
        string? cid = IsConnected && _codec.SupportsCorrelationId ? _codec.ExtractCorrelationId(request) : null;
        return string.IsNullOrEmpty(cid)
            ? RequestFifoAsync<TResponse>(request, timeout, ct)
            : RequestCidAsync<TResponse>(request, cid!, timeout, ct);
    }

#if NET6_0_OR_GREATER
    [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
#endif
    private async ValueTask<TResponse> RequestFifoAsync<TResponse>(TMessage request, TimeSpan timeout, CancellationToken ct)
    {
        EnsureConnected();
        Messaging.FifoRequestSlot<TMessage>.ValidateTimeout(timeout);
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);

        long startTimestamp = _timeProvider.GetTimestamp();
        long startStopwatch = System.Diagnostics.Stopwatch.GetTimestamp();

        if (!_responses.TryAcquireFifoFast())
        {
            using var timeoutCts = CreateRequestDeadline(timeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            try
            {
                await _responses.WaitForFifoAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                _healthTracker.RecordError(1);
                throw CreateTimeoutError(request, timeout);
            }
        }

        bool sent = false;
        bool responseReceived = false;
        Messaging.FifoRequestSlot<TMessage>? slot = null;
        try
        {
            EnsureConnected();
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);

            slot = _responses.BeginFifo(timeout, ct);
            var cmd = Outbound.OutboundCommand<TMessage>.Rent(
                request,
                isUrgent: false,
                ct,
                () => slot.IsCanceled || slot.IsTimedOut);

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

            var responseMsg = await slot.WaitAsync().ConfigureAwait(false);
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

            System.Diagnostics.Debug.WriteLine($"[KableSession] FIFO request faulted: {ex.Message}");
            if (sent && !responseReceived) OnConnectionClosed();
            throw;
        }
        finally
        {
            _responses.EndFifo();
        }
    }

#if NET6_0_OR_GREATER
    [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
#endif
    private async ValueTask<TResponse> RequestCidAsync<TResponse>(TMessage request, string cid, TimeSpan timeout, CancellationToken ct)
    {
        EnsureConnected();
        Messaging.FifoRequestSlot<TMessage>.ValidateTimeout(timeout);
        long startTimestamp = _timeProvider.GetTimestamp();
        long startStopwatch = System.Diagnostics.Stopwatch.GetTimestamp();

        using var timeoutCts = CreateRequestDeadline(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var effectiveToken = linkedCts.Token;

        var tcs = _responses.Reserve(cid);
        var cmd = Outbound.OutboundCommand<TMessage>.Rent(request, isUrgent: false, effectiveToken);
        try
        {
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

            var responseMsg = await WaitWithCancellationAsync(tcs.Task, effectiveToken).ConfigureAwait(false);
            var latency = _timeProvider.GetElapsedTime(startTimestamp);
            _healthTracker.RecordRttTicks(System.Diagnostics.Stopwatch.GetTimestamp() - startStopwatch);
            TraceRequestPacket(responseMsg, PacketDirection.Rx, CommTrafficContext.CurrentKind, "RESP_RX", latency);

            return ConvertResponse<TResponse>(responseMsg);
        }
        catch (ChannelClosedException cce)
        {
            _healthTracker.RecordError(1);
            throw new DeviceDisconnectedException("Hardware connection has been disconnected.", cce);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            _healthTracker.RecordError(1);
            throw TraceAndBuildTimeout(request, timeout);
        }
        finally
        {
            _responses.Release(cid, tcs);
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
