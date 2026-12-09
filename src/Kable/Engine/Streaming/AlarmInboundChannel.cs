namespace Kable.Engine.Streaming;

using System;
using System.Threading.Channels;
using Kable.Core;
using Kable.Engine.Alarms;
using Kable.Exceptions;
using Kable.Observability;

/// <summary>
/// Owns the bounded alarm channel and overflow policy (spool, drop-oldest, or fail-fast abort).
/// </summary>
internal sealed class AlarmInboundChannel<TMessage>
{
    private readonly Channel<TMessage> _channel;
    private readonly KableSessionOptions<TMessage> _options;
    private readonly AlarmSpoolWorker<TMessage> _spool;
    private readonly ICommObserver? _observer;
    private readonly Action<Exception> _onFatalOverflow;

    internal ChannelReader<TMessage> Reader => _channel.Reader;

    internal AlarmInboundChannel(
        KableSessionOptions<TMessage> options,
        AlarmSpoolWorker<TMessage> spool,
        ICommObserver? observer,
        Action<Exception> onFatalOverflow)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _spool = spool ?? throw new ArgumentNullException(nameof(spool));
        _observer = observer;
        _onFatalOverflow = onFatalOverflow ?? throw new ArgumentNullException(nameof(onFatalOverflow));
        _channel = Channel.CreateBounded<TMessage>(new BoundedChannelOptions(options.AlarmQueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = false,
            SingleReader = false
        });
    }

    internal void Complete(Exception? error) => _channel.Writer.TryComplete(error);

    internal void Enqueue(TMessage message, bool isConnected)
    {
        if (_channel.Writer.TryWrite(message))
        {
            _observer?.OnPacketTrace(new PacketTraceRecord(
                DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
                "STREAM", ReadOnlyMemory<byte>.Empty, message?.ToString(), TimeSpan.Zero));
            return;
        }

        if (!isConnected || _channel.Reader.Completion.IsCompleted)
        {
            return;
        }

        HandleOverflow(message);
    }

    private void HandleOverflow(TMessage message)
    {
        switch (_options.AlarmOverflowMode)
        {
            case AlarmOverflowMode.SpoolToStorage:
                if (_spool.TryEnqueue(message))
                {
                    _observer?.OnPacketTrace(new PacketTraceRecord(
                        DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
                        "ALARM_ENQUEUED_TO_SPOOL", ReadOnlyMemory<byte>.Empty,
                        $"Enqueued overflowed alarm ({message}) to background spool queue.",
                        TimeSpan.Zero, LogLevel.Warning));
                    return;
                }

                var spoolOverflowEx = new AlarmBufferOverflowException(
                    $"Alarm spool queue capacity ({_options.AlarmSpoolQueueCapacity}) saturated. Aborting session to prevent data loss.");
                _observer?.OnPacketTrace(new PacketTraceRecord(
                    DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
                    "ALARM_SPOOL_OVERFLOW_FAILFAST", ReadOnlyMemory<byte>.Empty, spoolOverflowEx.Message, TimeSpan.Zero, LogLevel.Critical));
                _onFatalOverflow(spoolOverflowEx);
                throw spoolOverflowEx;

            case AlarmOverflowMode.DropOldestWithWarning:
                if (_channel.Reader.TryRead(out var droppedOldAlarm))
                {
                    _observer?.OnPacketTrace(new PacketTraceRecord(
                        DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
                        "ALARM_DROPPED_WARNING", ReadOnlyMemory<byte>.Empty,
                        $"CRITICAL: Dropped oldest alarm ({droppedOldAlarm}) due to alarm queue saturation.",
                        TimeSpan.Zero, LogLevel.Critical));
                }
                _channel.Writer.TryWrite(message);
                return;

            case AlarmOverflowMode.ThrowAndAbort:
            default:
                var ex = new AlarmBufferOverflowException(
                    $"Alarm queue capacity ({_options.AlarmQueueCapacity}) saturated by slow consumer. Aborting session to prevent silent alarm loss.");
                _observer?.OnPacketTrace(new PacketTraceRecord(
                    DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
                    "ALARM_BUFFER_OVERFLOW_FAILFAST", ReadOnlyMemory<byte>.Empty, ex.Message, TimeSpan.Zero, LogLevel.Critical));
                _onFatalOverflow(ex);
                throw ex;
        }
    }
}
