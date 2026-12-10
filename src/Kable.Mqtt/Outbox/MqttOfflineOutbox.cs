namespace Kable.Mqtt.Outbox;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MQTTnet;

/// <summary>
/// Thread-safe bounded offline queue storing MQTT messages while disconnected and draining them in FIFO order on reconnect.
/// </summary>
public sealed class MqttOfflineOutbox
{
    private readonly object _gate = new();
    private readonly Queue<MqttApplicationMessage> _queue;
    private long _droppedFromOutbox;

    public MqttOfflineOutbox(int capacity, MqttOutboxFullMode fullMode = MqttOutboxFullMode.DropOldest)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        if (!Enum.IsDefined(fullMode))
        {
            throw new ArgumentOutOfRangeException(nameof(fullMode));
        }

        Capacity = capacity;
        FullMode = fullMode;
        _queue = new Queue<MqttApplicationMessage>(Math.Min(capacity, 256));
    }

    public int Capacity { get; }
    public MqttOutboxFullMode FullMode { get; }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _queue.Count;
            }
        }
    }

    public long DroppedFromOutbox => Interlocked.Read(ref _droppedFromOutbox);

    public bool TryEnqueue(MqttApplicationMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        lock (_gate)
        {
            if (_queue.Count >= Capacity)
            {
                if (FullMode == MqttOutboxFullMode.DropOldest)
                {
                    _queue.Dequeue();
                    Interlocked.Increment(ref _droppedFromOutbox);
                    _queue.Enqueue(message);
                    return true;
                }

                Interlocked.Increment(ref _droppedFromOutbox);
                return false;
            }

            _queue.Enqueue(message);
            return true;
        }
    }

    public bool TryDequeue(out MqttApplicationMessage? message)
    {
        lock (_gate)
        {
            return _queue.TryDequeue(out message);
        }
    }

    internal bool TryPeekHead(out MqttApplicationMessage? message)
    {
        lock (_gate)
        {
            return _queue.TryPeek(out message);
        }
    }

    internal bool TryCompleteHead(MqttApplicationMessage expected)
    {
        lock (_gate)
        {
            if (_queue.TryPeek(out var current) && ReferenceEquals(current, expected))
            {
                _queue.Dequeue();
                return true;
            }

            return false;
        }
    }

    public async Task<int> DrainAsync(
        Func<MqttApplicationMessage, CancellationToken, Task> publishAsync,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(publishAsync);

        int drained = 0;
        while (!ct.IsCancellationRequested && TryPeekHead(out var message))
        {
            await publishAsync(message!, ct).ConfigureAwait(false);
            TryCompleteHead(message!);
            drained++;
        }

        return drained;
    }
}
