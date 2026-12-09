namespace Kable.Engine;

using System;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Observability;

public sealed partial class KableSession<TMessage>
{
    private readonly Streaming.AlarmInboundChannel<TMessage> _alarmChannel;
    private readonly Streaming.InboundDelivery<TMessage> _delivery;
    private readonly Streaming.SessionStreamMultiplexer<TMessage> _streamMultiplexer;

    public long DroppedTelemetryCount => _delivery.DroppedCount;

    private bool DefaultIsAlarm(TMessage message)
    {
        return _codec is Kable.Codecs.IAlarmMessageClassifier<TMessage> classifier && classifier.IsAlarmMessage(message);
    }

    private ValueTask EnqueueIncomingMessageAsync(TMessage message, bool isAlarm)
    {
        if (isAlarm)
        {
            _alarmChannel.Enqueue(message, _lifecycle.IsConnectedFlag);
            return default;
        }

        _delivery.Publish(message);
        _observer?.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
            "STREAM", ReadOnlyMemory<byte>.Empty, message?.ToString(), TimeSpan.Zero));
        return default;
    }
}
