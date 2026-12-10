namespace Kable.OpcUa.Tests;

internal sealed class TestTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<TestTimer> _timers = [];
    private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public List<TimeSpan> RecordedDelays { get; } = [];

    public void ClearRecordedDelays()
    {
        lock (_gate)
        {
            RecordedDelays.Clear();
        }
    }

    public bool HasRecordedDelay(TimeSpan delay)
    {
        lock (_gate)
        {
            return RecordedDelays.Contains(delay);
        }
    }

    public int ActiveTimerCount
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count(t => !t.Disposed && t.FireAt != DateTimeOffset.MaxValue);
            }
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _utcNow;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        lock (_gate)
        {
            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                RecordedDelays.Add(dueTime);
            }

            var fireAt = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : _utcNow + dueTime;
            var timer = new TestTimer(this, callback, state, fireAt, period);
            _timers.Add(timer);
            return timer;
        }
    }

    public void Advance(TimeSpan delta)
    {
        List<(TimerCallback Callback, object? State)> due = [];
        lock (_gate)
        {
            _utcNow += delta;
            for (int i = _timers.Count - 1; i >= 0; i--)
            {
                var timer = _timers[i];
                if (timer.Disposed)
                {
                    _timers.RemoveAt(i);
                    continue;
                }

                if (timer.FireAt <= _utcNow)
                {
                    due.Add((timer.Callback, timer.State));
                    timer.FireAt = timer.Period == Timeout.InfiniteTimeSpan || timer.Period <= TimeSpan.Zero
                        ? DateTimeOffset.MaxValue
                        : _utcNow + timer.Period;
                }
            }
        }

        foreach (var (callback, state) in due)
        {
            callback(state);
        }
    }

    private sealed class TestTimer(
        TestTimeProvider owner,
        TimerCallback callback,
        object? state,
        DateTimeOffset fireAt,
        TimeSpan period) : ITimer
    {
        public TimerCallback Callback { get; } = callback;
        public object? State { get; } = state;
        public DateTimeOffset FireAt { get; set; } = fireAt;
        public TimeSpan Period { get; private set; } = period;
        public bool Disposed { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                if (Disposed)
                {
                    return false;
                }

                Period = period;
                FireAt = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : owner._utcNow + dueTime;
                return true;
            }
        }

        public void Dispose()
        {
            lock (owner._gate)
            {
                Disposed = true;
                FireAt = DateTimeOffset.MaxValue;
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
