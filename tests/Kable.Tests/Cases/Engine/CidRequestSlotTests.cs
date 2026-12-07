namespace Kable.Tests.Cases.Engine;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Engine.Messaging;
using Kable.Engine.Outbound;
using Kable.Exceptions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class CidRequestSlotTests
{
    [Fact]
    public async Task Pool_Reuse_10000Iterations_CompletesWithoutCorruptingState()
    {
        var clock = new FakeTimeProvider();
        using var pool = new CidSlotPool<int>(clock);

        for (int i = 0; i < 10_000; i++)
        {
            CidRequestSlot<int> slot = pool.Rent(TimeSpan.FromSeconds(1), CancellationToken.None);
            try
            {
                slot.IsSent.Should().BeFalse();
                slot.MarkSent();
                slot.IsSent.Should().BeTrue();
                if ((i & 1) == 0)
                {
                    slot.TrySetResult(i).Should().BeTrue();
                    (await slot.WaitAsync()).Should().Be(i);
                }
                else
                {
                    ValueTask<int> wait = slot.WaitAsync();
                    slot.TrySetResult(i).Should().BeTrue();
                    (await wait).Should().Be(i);
                }
            }
            finally { pool.Return(slot).Should().Be(FifoSlotOutcome.Completed); }
        }
        pool.PoolCount.Should().Be(1);
    }

    [Fact]
    public void Pool_ExceedingMaxPoolSize_DisposesExcessSlots()
    {
        var trackingProvider = new TrackingTimeProvider(new FakeTimeProvider());
        var pool = new CidSlotPool<string>(trackingProvider);
        var rented = new List<CidRequestSlot<string>>(70);
        for (int i = 0; i < 70; i++) rented.Add(pool.Rent(TimeSpan.FromSeconds(5)));

        trackingProvider.Timers.Should().HaveCount(70);
        foreach (CidRequestSlot<string> slot in rented) pool.Return(slot).Should().Be(FifoSlotOutcome.Pending);

        pool.PoolCount.Should().Be(64);
        trackingProvider.DisposedCount.Should().Be(6);
        pool.Dispose();
        pool.PoolCount.Should().Be(0);
        trackingProvider.DisposedCount.Should().Be(70);
    }

    [Fact]
    public async Task Timeout_WithFakeTimeProvider_SetsTimedOutOutcomeAndThrowsTimeoutException()
    {
        var clock = new FakeTimeProvider();
        using var slot = new CidRequestSlot<string>(clock);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        Task<string> waitTask = slot.WaitAsync().AsTask();

        clock.Advance(TimeSpan.FromSeconds(4));
        waitTask.IsCompleted.Should().BeFalse();
        slot.IsTimedOut.Should().BeFalse();
        ((IOutboundCancellationSource)slot).IsCanceled.Should().BeFalse();
        slot.Outcome.Should().Be(FifoSlotOutcome.Pending);

        clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<TimeoutException>(() => waitTask);
        slot.IsTimedOut.Should().BeTrue();
        slot.IsCanceled.Should().BeFalse();
        ((IOutboundCancellationSource)slot).IsCanceled.Should().BeTrue();
        slot.TrySetResult("late").Should().BeFalse();
        slot.End().Should().Be(FifoSlotOutcome.TimedOut);
    }

    [Fact]
    public async Task StaleTimerCallback_FromPreviousGeneration_DoesNotTimeoutNextGeneration()
    {
        var clock = new FakeTimeProvider();
        var trackingProvider = new TrackingTimeProvider(clock);
        using var pool = new CidSlotPool<string>(trackingProvider);

        CidRequestSlot<string> gen1 = pool.Rent(TimeSpan.FromMilliseconds(100));
        trackingProvider.Timers.Should().ContainSingle();
        TrackingTimer timer = trackingProvider.Timers[0];

        gen1.TrySetResult("gen1").Should().BeTrue();
        (await gen1.WaitAsync()).Should().Be("gen1");
        pool.Return(gen1).Should().Be(FifoSlotOutcome.Completed);

        timer.InvokeCapturedCallback();
        gen1.Outcome.Should().Be(FifoSlotOutcome.Completed);

        CidRequestSlot<string> gen2 = pool.Rent(TimeSpan.FromMilliseconds(500));
        gen2.Should().BeSameAs(gen1);
        ValueTask<string> gen2Wait = gen2.WaitAsync();

        timer.InvokeCapturedCallback();
        gen2.IsTimedOut.Should().BeFalse();
        gen2.Outcome.Should().Be(FifoSlotOutcome.Pending);

        gen2.TrySetResult("gen2").Should().BeTrue();
        (await gen2Wait).Should().Be("gen2");
        pool.Return(gen2).Should().Be(FifoSlotOutcome.Completed);
    }

    [Fact]
    public async Task CallerCancellation_BeforeBegin_CompletesImmediatelyWithCanceled()
    {
        var clock = new FakeTimeProvider();
        using var slot = new CidRequestSlot<string>(clock);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        slot.Begin(TimeSpan.FromSeconds(10), cts.Token);
        slot.IsCanceled.Should().BeTrue();
        slot.IsTimedOut.Should().BeFalse();
        ((IOutboundCancellationSource)slot).IsCanceled.Should().BeTrue();
        slot.Outcome.Should().Be(FifoSlotOutcome.CallerCanceled);

        OperationCanceledException ex = await Assert.ThrowsAsync<OperationCanceledException>(() => slot.WaitAsync().AsTask());
        ex.CancellationToken.Should().Be(cts.Token);
        slot.End().Should().Be(FifoSlotOutcome.CallerCanceled);

        clock.Advance(TimeSpan.FromSeconds(20));
        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        slot.TrySetResult("after-cancel").Should().BeTrue();
        (await slot.WaitAsync()).Should().Be("after-cancel");
        slot.End().Should().Be(FifoSlotOutcome.Completed);
    }

    [Fact]
    public async Task CallerCancellation_DuringWait_SetsCallerCanceledAndDisarmsTimer()
    {
        var clock = new FakeTimeProvider();
        using var slot = new CidRequestSlot<string>(clock);
        using var cts = new CancellationTokenSource();

        slot.Begin(TimeSpan.FromSeconds(10), cts.Token);
        Task<string> waitTask = slot.WaitAsync().AsTask();
        cts.Cancel();

        OperationCanceledException ex = await Assert.ThrowsAsync<OperationCanceledException>(() => waitTask);
        ex.CancellationToken.Should().Be(cts.Token);
        slot.IsCanceled.Should().BeTrue();
        slot.IsTimedOut.Should().BeFalse();
        ((IOutboundCancellationSource)slot).IsCanceled.Should().BeTrue();
        slot.TrySetResult("late").Should().BeFalse();

        clock.Advance(TimeSpan.FromSeconds(15));
        slot.End().Should().Be(FifoSlotOutcome.CallerCanceled);
    }

    [Fact]
    public async Task TryFail_DuringAndBeforeWait_SetsFaultedAndPropagatesException()
    {
        var clock = new FakeTimeProvider();
        using var slot = new CidRequestSlot<string>(clock);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        Task<string> waitTask = slot.WaitAsync().AsTask();
        var disconnectEx = new DeviceDisconnectedException("transport lost");
        slot.TryFail(disconnectEx).Should().BeTrue();
        slot.TrySetResult("too-late").Should().BeFalse();
        ((IOutboundCancellationSource)slot).IsCanceled.Should().BeFalse();

        (await Assert.ThrowsAsync<DeviceDisconnectedException>(() => waitTask)).Should().BeSameAs(disconnectEx);
        slot.End().Should().Be(FifoSlotOutcome.Faulted);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        var secondEx = new InvalidOperationException("broken");
        slot.TryFail(secondEx).Should().BeTrue();
        (await Assert.ThrowsAsync<InvalidOperationException>(() => slot.WaitAsync().AsTask())).Should().BeSameAs(secondEx);
        slot.End().Should().Be(FifoSlotOutcome.Faulted);
    }

    [Fact]
    public async Task End_WithoutWaitAsync_ResetsSlotForSubsequentReuse()
    {
        var clock = new FakeTimeProvider();
        using var slot = new CidRequestSlot<string>(clock);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        slot.End().Should().Be(FifoSlotOutcome.Pending);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        slot.TrySetResult("unused").Should().BeTrue();
        slot.End().Should().Be(FifoSlotOutcome.Completed);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        slot.TrySetResult("recovered").Should().BeTrue();
        (await slot.WaitAsync()).Should().Be("recovered");
        slot.End().Should().Be(FifoSlotOutcome.Completed);
    }

    [Fact]
    public void MarkSent_ResetsOnReturnAndNextRent()
    {
        var clock = new FakeTimeProvider();
        using var pool = new CidSlotPool<string>(clock);

        CidRequestSlot<string> first = pool.Rent(TimeSpan.FromSeconds(5));
        first.IsSent.Should().BeFalse();
        first.MarkSent();
        first.IsSent.Should().BeTrue();
        pool.Return(first).Should().Be(FifoSlotOutcome.Pending);
        first.IsSent.Should().BeFalse();

        CidRequestSlot<string> second = pool.Rent(TimeSpan.FromSeconds(5));
        second.Should().BeSameAs(first);
        second.IsSent.Should().BeFalse();
        pool.Return(second);
    }

    [Fact]
    public async Task Dispose_SlotAndPool_FaultsPendingWaiterAndDisposesInFlightReturn()
    {
        var clock = new FakeTimeProvider();
        var slot = new CidRequestSlot<string>(clock);
        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        Task<string> waitTask = slot.WaitAsync().AsTask();

        slot.Dispose();
        slot.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => waitTask);
        slot.End().Should().Be(FifoSlotOutcome.Faulted);
        Assert.Throws<ObjectDisposedException>(() => slot.Begin(TimeSpan.FromSeconds(1)));

        var trackingProvider = new TrackingTimeProvider(clock);
        var pool = new CidSlotPool<string>(trackingProvider);
        CidRequestSlot<string> inFlight = pool.Rent(TimeSpan.FromSeconds(5));
        pool.Dispose();

        Assert.Throws<ObjectDisposedException>(() => pool.Rent(TimeSpan.FromSeconds(1)));
        pool.Return(inFlight).Should().Be(FifoSlotOutcome.Pending);
        trackingProvider.DisposedCount.Should().Be(1);
    }

    private sealed class TrackingTimeProvider(TimeProvider inner) : TimeProvider
    {
        public List<TrackingTimer> Timers { get; } = [];
        public int DisposedCount { get; private set; }
        public override long TimestampFrequency => inner.TimestampFrequency;
        public override long GetTimestamp() => inner.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var wrapper = new TrackingTimer(inner.CreateTimer(callback, state, dueTime, period), callback, state, () => DisposedCount++);
            Timers.Add(wrapper);
            return wrapper;
        }
    }

    private sealed class TrackingTimer(ITimer inner, TimerCallback callback, object? state, Action onDispose) : ITimer
    {
        private int _disposed;
        public void InvokeCapturedCallback() => callback(state);
        public bool Change(TimeSpan dueTime, TimeSpan period) => inner.Change(dueTime, period);
        public void Dispose() { if (Interlocked.Exchange(ref _disposed, 1) == 0) onDispose(); inner.Dispose(); }
        public ValueTask DisposeAsync() { if (Interlocked.Exchange(ref _disposed, 1) == 0) onDispose(); return inner.DisposeAsync(); }
    }
}
