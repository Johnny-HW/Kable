namespace Kable.Mqtt.Tests;

internal sealed class TestTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<TestTimer> _timers = [];
    private readonly List<(int TargetCount, TaskCompletionSource Waiter)> _delayWaiters = [];
    private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public List<TimeSpan> RecordedDelays { get; } = [];

    public Task WaitForDelayCountAsync(int targetCount, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (RecordedDelays.Count >= targetCount)
            {
                return Task.CompletedTask;
            }

            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _delayWaiters.Add((targetCount, waiter));
            return waiter.Task.WaitAsync(cancellationToken);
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
        List<TaskCompletionSource>? satisfied = null;
        TestTimer timer;
        lock (_gate)
        {
            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                RecordedDelays.Add(dueTime);
                int count = RecordedDelays.Count;
                for (int i = _delayWaiters.Count - 1; i >= 0; i--)
                {
                    if (count >= _delayWaiters[i].TargetCount)
                    {
                        satisfied ??= [];
                        satisfied.Add(_delayWaiters[i].Waiter);
                        _delayWaiters.RemoveAt(i);
                    }
                }
            }

            var fireAt = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : _utcNow + dueTime;
            timer = new TestTimer(this, callback, state, fireAt, period);
            _timers.Add(timer);
        }

        if (satisfied is not null)
        {
            foreach (var waiter in satisfied)
            {
                waiter.TrySetResult();
            }
        }

        return timer;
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
