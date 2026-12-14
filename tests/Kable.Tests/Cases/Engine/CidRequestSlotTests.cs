namespace Kable.Tests.Cases.Engine;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine.Messaging;
using Kable.Engine.Outbound;
using Kable.Exceptions;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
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
                slot.IsSent.ShouldBeFalse();
                slot.MarkSent();
                slot.IsSent.ShouldBeTrue();
                if ((i & 1) == 0)
                {
                    slot.TrySetResult(i).ShouldBeTrue();
                    (await slot.WaitAsync()).ShouldBe(i);
                }
                else
                {
                    ValueTask<int> wait = slot.WaitAsync();
                    slot.TrySetResult(i).ShouldBeTrue();
                    (await wait).ShouldBe(i);
                }
            }
            finally { pool.Return(slot).ShouldBe(FifoSlotOutcome.Completed); }
        }
        pool.PoolCount.ShouldBe(1);
    }

    [Fact]
    public void Pool_ExceedingMaxPoolSize_DisposesExcessSlots()
    {
        var trackingProvider = new TrackingTimeProvider(new FakeTimeProvider());
        var pool = new CidSlotPool<string>(trackingProvider);
        var rented = new List<CidRequestSlot<string>>(70);
        for (int i = 0; i < 70; i++) rented.Add(pool.Rent(TimeSpan.FromSeconds(5)));

        trackingProvider.Timers.Count().ShouldBe(70);
        foreach (CidRequestSlot<string> slot in rented) pool.Return(slot).ShouldBe(FifoSlotOutcome.Pending);

        pool.PoolCount.ShouldBe(64);
        trackingProvider.DisposedCount.ShouldBe(6);
        pool.Dispose();
        pool.PoolCount.ShouldBe(0);
        trackingProvider.DisposedCount.ShouldBe(70);
    }

    [Fact]
    public async Task Timeout_WithFakeTimeProvider_SetsTimedOutOutcomeAndThrowsTimeoutException()
    {
        var clock = new FakeTimeProvider();
        using var slot = new CidRequestSlot<string>(clock);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        Task<string> waitTask = slot.WaitAsync().AsTask();

        clock.Advance(TimeSpan.FromSeconds(4));
        waitTask.IsCompleted.ShouldBeFalse();
        slot.IsTimedOut.ShouldBeFalse();
        ((IOutboundCancellationSource)slot).IsCanceled.ShouldBeFalse();
        slot.Outcome.ShouldBe(FifoSlotOutcome.Pending);

        clock.Advance(TimeSpan.FromSeconds(1));
        await Should.ThrowAsync<TimeoutException>(() => waitTask);
        slot.IsTimedOut.ShouldBeTrue();
        slot.IsCanceled.ShouldBeFalse();
        ((IOutboundCancellationSource)slot).IsCanceled.ShouldBeTrue();
        slot.TrySetResult("late").ShouldBeFalse();
        slot.End().ShouldBe(FifoSlotOutcome.TimedOut);
    }

    [Fact]
    public async Task StaleTimerCallback_FromPreviousGeneration_DoesNotTimeoutNextGeneration()
    {
        var clock = new FakeTimeProvider();
        var trackingProvider = new TrackingTimeProvider(clock);
        using var pool = new CidSlotPool<string>(trackingProvider);

        CidRequestSlot<string> gen1 = pool.Rent(TimeSpan.FromMilliseconds(100));
        trackingProvider.Timers.ShouldHaveSingleItem();
        TrackingTimer timer = trackingProvider.Timers[0];

        gen1.TrySetResult("gen1").ShouldBeTrue();
        (await gen1.WaitAsync()).ShouldBe("gen1");
        pool.Return(gen1).ShouldBe(FifoSlotOutcome.Completed);

        timer.InvokeCapturedCallback();
        gen1.Outcome.ShouldBe(FifoSlotOutcome.Completed);

        CidRequestSlot<string> gen2 = pool.Rent(TimeSpan.FromMilliseconds(500));
        gen2.ShouldBeSameAs(gen1);
        ValueTask<string> gen2Wait = gen2.WaitAsync();

        timer.InvokeCapturedCallback();
        gen2.IsTimedOut.ShouldBeFalse();
        gen2.Outcome.ShouldBe(FifoSlotOutcome.Pending);

        gen2.TrySetResult("gen2").ShouldBeTrue();
        (await gen2Wait).ShouldBe("gen2");
        pool.Return(gen2).ShouldBe(FifoSlotOutcome.Completed);
    }

    [Fact]
    public async Task CallerCancellation_BeforeBegin_CompletesImmediatelyWithCanceled()
    {
        var clock = new FakeTimeProvider();
        using var slot = new CidRequestSlot<string>(clock);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        slot.Begin(TimeSpan.FromSeconds(10), cts.Token);
        slot.IsCanceled.ShouldBeTrue();
        slot.IsTimedOut.ShouldBeFalse();
        ((IOutboundCancellationSource)slot).IsCanceled.ShouldBeTrue();
        slot.Outcome.ShouldBe(FifoSlotOutcome.CallerCanceled);

        OperationCanceledException ex = await Should.ThrowAsync<OperationCanceledException>(() => slot.WaitAsync().AsTask());
        ex.CancellationToken.ShouldBe(cts.Token);
        slot.End().ShouldBe(FifoSlotOutcome.CallerCanceled);

        clock.Advance(TimeSpan.FromSeconds(20));
        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        slot.TrySetResult("after-cancel").ShouldBeTrue();
        (await slot.WaitAsync()).ShouldBe("after-cancel");
        slot.End().ShouldBe(FifoSlotOutcome.Completed);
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

        OperationCanceledException ex = await Should.ThrowAsync<OperationCanceledException>(() => waitTask);
        ex.CancellationToken.ShouldBe(cts.Token);
        slot.IsCanceled.ShouldBeTrue();
        slot.IsTimedOut.ShouldBeFalse();
        ((IOutboundCancellationSource)slot).IsCanceled.ShouldBeTrue();
        slot.TrySetResult("late").ShouldBeFalse();

        clock.Advance(TimeSpan.FromSeconds(15));
        slot.End().ShouldBe(FifoSlotOutcome.CallerCanceled);
    }

    [Fact]
    public async Task TryFail_DuringAndBeforeWait_SetsFaultedAndPropagatesException()
    {
        var clock = new FakeTimeProvider();
        using var slot = new CidRequestSlot<string>(clock);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        Task<string> waitTask = slot.WaitAsync().AsTask();
        var disconnectEx = new DeviceDisconnectedException("transport lost");
        slot.TryFail(disconnectEx).ShouldBeTrue();
        slot.TrySetResult("too-late").ShouldBeFalse();
        ((IOutboundCancellationSource)slot).IsCanceled.ShouldBeFalse();

        (await Should.ThrowAsync<DeviceDisconnectedException>(() => waitTask)).ShouldBeSameAs(disconnectEx);
        slot.End().ShouldBe(FifoSlotOutcome.Faulted);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        var secondEx = new InvalidOperationException("broken");
        slot.TryFail(secondEx).ShouldBeTrue();
        (await Should.ThrowAsync<InvalidOperationException>(() => slot.WaitAsync().AsTask())).ShouldBeSameAs(secondEx);
        slot.End().ShouldBe(FifoSlotOutcome.Faulted);
    }

    [Fact]
    public async Task End_WithoutWaitAsync_ResetsSlotForSubsequentReuse()
    {
        var clock = new FakeTimeProvider();
        using var slot = new CidRequestSlot<string>(clock);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        slot.End().ShouldBe(FifoSlotOutcome.Pending);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        slot.TrySetResult("unused").ShouldBeTrue();
        slot.End().ShouldBe(FifoSlotOutcome.Completed);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        slot.TrySetResult("recovered").ShouldBeTrue();
        (await slot.WaitAsync()).ShouldBe("recovered");
        slot.End().ShouldBe(FifoSlotOutcome.Completed);
    }

    [Fact]
    public void MarkSent_ResetsOnReturnAndNextRent()
    {
        var clock = new FakeTimeProvider();
        using var pool = new CidSlotPool<string>(clock);

        CidRequestSlot<string> first = pool.Rent(TimeSpan.FromSeconds(5));
        first.IsSent.ShouldBeFalse();
        first.MarkSent();
        first.IsSent.ShouldBeTrue();
        pool.Return(first).ShouldBe(FifoSlotOutcome.Pending);
        first.IsSent.ShouldBeFalse();

        CidRequestSlot<string> second = pool.Rent(TimeSpan.FromSeconds(5));
        second.ShouldBeSameAs(first);
        second.IsSent.ShouldBeFalse();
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
        await Should.ThrowAsync<ObjectDisposedException>(() => waitTask);
        slot.End().ShouldBe(FifoSlotOutcome.Faulted);
        Should.Throw<ObjectDisposedException>(() => slot.Begin(TimeSpan.FromSeconds(1)));

        var trackingProvider = new TrackingTimeProvider(clock);
        var pool = new CidSlotPool<string>(trackingProvider);
        CidRequestSlot<string> inFlight = pool.Rent(TimeSpan.FromSeconds(5));
        pool.Dispose();

        Should.Throw<ObjectDisposedException>(() => pool.Rent(TimeSpan.FromSeconds(1)));
        pool.Return(inFlight).ShouldBe(FifoSlotOutcome.Pending);
        trackingProvider.DisposedCount.ShouldBe(1);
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
