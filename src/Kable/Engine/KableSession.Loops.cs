namespace Kable.Engine;

using System;
using System.Collections.Generic;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;
using Kable.Observability;

public sealed partial class KableSession<TMessage>
{
    private async Task ReadLoopAsync()
    {
        var input = _context!.Input;
        var token = _lifecycle.SessionToken;

        try
        {
            while (!token.IsCancellationRequested)
            {
                var result = await input.ReadAsync(token).ConfigureAwait(false);
                var buffer = result.Buffer;

                while (_decoder.TryRead(ref buffer, out var message))
                {
                    Volatile.Write(ref _lastInboundTicks, _timeProvider.GetTimestamp());
                    _healthTracker.RecordRx(1);
                    try { await DispatchMessageAsync(message).ConfigureAwait(false); }
                    catch (KableException) { throw; }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        _observer?.OnPacketTrace(new PacketTraceRecord(DateTime.UtcNow, PacketDirection.Rx,
                            TrafficKind.SpontaneousAlarm, "DISPATCH_MESSAGE_FAULT", ReadOnlyMemory<byte>.Empty,
                            $"{error.GetType().Name}: {error.Message}", TimeSpan.Zero, LogLevel.Error));
                    }
                }

                input.AdvanceTo(buffer.Start, buffer.End);
                if (result.IsCompleted || result.IsCanceled) break;
            }
        }
        catch (OperationCanceledException)
        {
            // Normal cooperative cancellation
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _healthTracker.RecordError(1);
            _observer?.OnPacketTrace(new PacketTraceRecord(
                DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
                "READ_LOOP_FAULT", ReadOnlyMemory<byte>.Empty,
                $"{ex.GetType().Name}: {ex.Message}", TimeSpan.Zero, LogLevel.Error));
            OnConnectionClosed(ex is KableException ? ex : new DeviceDisconnectedException("Inbound processing failed.", ex));
        }
        finally
        {
            OnConnectionClosed();
        }
    }

    private async ValueTask DispatchMessageAsync(TMessage message)
    {
        Volatile.Write(ref _lastInboundTicks, _timeProvider.GetTimestamp());

        if (_heartbeatOptions?.IsPongResponse != null && _heartbeatOptions.IsPongResponse(message))
        {
            return;
        }

        // Autonomous / Unsolicited stream or Alarm check (Alarms must never be consumed as command responses)
        bool isAutonomous = _codec.IsAutonomousMessage(message);
        bool isAlarm = _sessionOptions.IsAlarmMessage != null
            ? _sessionOptions.IsAlarmMessage(message)
            : DefaultIsAlarm(message);

        if (isAutonomous || isAlarm)
        {
            await EnqueueIncomingMessageAsync(message, isAlarm).ConfigureAwait(false);
            return;
        }

        if (_responses.TryRoute(message)) return;

        // Fallback to incoming stream
        await EnqueueIncomingMessageAsync(message, isAlarm).ConfigureAwait(false);
    }

    private async Task HeartbeatLoopAsync()
    {
        if (_heartbeatOptions == null) return;
        var checkInterval = TimeSpan.FromMilliseconds(Math.Max(10, _heartbeatOptions.Interval.TotalMilliseconds / 2));
        Task? pendingPing = null;
        var sessionToken = _lifecycle.SessionToken;

        try
        {
            while (!sessionToken.IsCancellationRequested)
            {
                var timeProvider = _heartbeatOptions.TimeProvider;
#if NET8_0_OR_GREATER
                await Task.Delay(checkInterval, timeProvider, sessionToken).ConfigureAwait(false);
#else
                await Task.Delay(checkInterval, sessionToken).ConfigureAwait(false);
#endif
                if (CheckHeartbeatTimeout(timeProvider)) break;

                var (keepRunning, nextPing) = await TryDispatchHeartbeatPingAsync(pendingPing).ConfigureAwait(false);
                pendingPing = nextPing;
                if (!keepRunning) break;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (pendingPing != null)
                _ = pendingPing.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private bool CheckHeartbeatTimeout(TimeProvider timeProvider)
    {
        var elapsed = timeProvider.GetElapsedTime(Volatile.Read(ref _lastInboundTicks), timeProvider.GetTimestamp());
        if (elapsed <= _heartbeatOptions!.Timeout) return false;

        OnConnectionClosed();
        _observer?.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
            "HEARTBEAT_TIMEOUT", ReadOnlyMemory<byte>.Empty,
            $"Heartbeat timeout. No inbound traffic for {elapsed.TotalMilliseconds:F0}ms (limit: {_heartbeatOptions.Timeout.TotalMilliseconds:F0}ms).",
            elapsed, LogLevel.Critical));
        return true;
    }

    private async Task<(bool KeepRunning, Task? PendingPing)> TryDispatchHeartbeatPingAsync(Task? pendingPing)
    {
        try
        {
            if (pendingPing != null)
            {
                if (!pendingPing.IsCompleted) return (true, pendingPing);
                await pendingPing.ConfigureAwait(false);
                pendingPing = null;
            }

            var pingMsg = _heartbeatOptions!.PingFactory();
            var cmd = Outbound.OutboundCommand<TMessage>.CreateUnpooled(pingMsg, isUrgent: false, CancellationToken.None);
            if (_outboundQueue.TryEnqueueNormal(cmd)) return (true, cmd.CompletionTask);

            cmd.ReleaseUnqueued();
            return (true, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OnConnectionClosed(new DeviceDisconnectedException("Heartbeat failed.", ex));
            return (false, pendingPing);
        }
    }

}
