namespace Kable.Tests.Cases.Engine;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Engine.Messaging;
using Kable.Exceptions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class FifoRequestSlotTests
{
    [Fact]
    public async Task Reuse_10000Iterations_CompletesWithoutCorruptingState()
    {
        var clock = new FakeTimeProvider();
        using var slot = new FifoRequestSlot<int>(clock);

        for (int i = 0; i < 10_000; i++)
        {
            slot.Begin(TimeSpan.FromSeconds(1), CancellationToken.None);
            try
            {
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
            finally { slot.End().Should().Be(FifoSlotOutcome.Completed); }
        }
    }

    [Fact]
    public async Task Timeout_WithFakeTimeProvider_SetsTimedOutOutcomeAndThrowsTimeoutException()
    {
        var clock = new FakeTimeProvider();
        using var slot = new FifoRequestSlot<string>(clock);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        Task<string> waitTask = slot.WaitAsync().AsTask();

        clock.Advance(TimeSpan.FromSeconds(4));
        waitTask.IsCompleted.Should().BeFalse();
        slot.IsTimedOut.Should().BeFalse();
        slot.Outcome.Should().Be(FifoSlotOutcome.Pending);

        clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<TimeoutException>(() => waitTask);
        slot.IsTimedOut.Should().BeTrue();
        slot.IsCanceled.Should().BeFalse();
        slot.TrySetResult("late").Should().BeFalse();
        slot.End().Should().Be(FifoSlotOutcome.TimedOut);
    }

    [Fact]
    public async Task StaleTimerCallback_FromPreviousGeneration_DoesNotTimeoutNextGeneration()
    {
        var clock = new FakeTimeProvider();
        var interceptingProvider = new CapturingTimeProvider(clock);
        using var slot = new FifoRequestSlot<string>(interceptingProvider);

        slot.Begin(TimeSpan.FromMilliseconds(100), CancellationToken.None);
        interceptingProvider.Timers.Should().ContainSingle();
        var timer = interceptingProvider.Timers[0];

        slot.TrySetResult("gen1").Should().BeTrue();
        (await slot.WaitAsync()).Should().Be("gen1");
        slot.End().Should().Be(FifoSlotOutcome.Completed);

        timer.InvokeCapturedCallback();
        slot.Outcome.Should().Be(FifoSlotOutcome.Completed);

        slot.Begin(TimeSpan.FromMilliseconds(500), CancellationToken.None);
        ValueTask<string> gen2Wait = slot.WaitAsync();

        timer.InvokeCapturedCallback();
        slot.IsTimedOut.Should().BeFalse();
        slot.Outcome.Should().Be(FifoSlotOutcome.Pending);

        slot.TrySetResult("gen2").Should().BeTrue();
        (await gen2Wait).Should().Be("gen2");
        slot.End().Should().Be(FifoSlotOutcome.Completed);
    }

    [Fact]
    public async Task CallerCancellation_BeforeBegin_CompletesImmediatelyWithCanceled()
    {
        var clock = new FakeTimeProvider();
        using var slot = new FifoRequestSlot<string>(clock);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        slot.Begin(TimeSpan.FromSeconds(10), cts.Token);
        slot.IsCanceled.Should().BeTrue();
        slot.Outcome.Should().Be(FifoSlotOutcome.CallerCanceled);

        var ex = await Assert.ThrowsAsync<OperationCanceledException>(() => slot.WaitAsync().AsTask());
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
        using var slot = new FifoRequestSlot<string>(clock);
        using var cts = new CancellationTokenSource();

        slot.Begin(TimeSpan.FromSeconds(10), cts.Token);
        Task<string> waitTask = slot.WaitAsync().AsTask();
        cts.Cancel();

        var ex = await Assert.ThrowsAsync<OperationCanceledException>(() => waitTask);
        ex.CancellationToken.Should().Be(cts.Token);
        slot.IsCanceled.Should().BeTrue();
        slot.IsTimedOut.Should().BeFalse();
        slot.TrySetResult("late").Should().BeFalse();

        clock.Advance(TimeSpan.FromSeconds(15));
        slot.End().Should().Be(FifoSlotOutcome.CallerCanceled);
    }

    [Fact]
    public async Task TryFail_DuringAndBeforeWait_SetsFaultedAndPropagatesException()
    {
        var clock = new FakeTimeProvider();
        using var slot = new FifoRequestSlot<string>(clock);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        Task<string> waitTask = slot.WaitAsync().AsTask();
        var disconnectEx = new DeviceDisconnectedException("transport lost");
        slot.TryFail(disconnectEx).Should().BeTrue();
        slot.TrySetResult("too-late").Should().BeFalse();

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
        using var slot = new FifoRequestSlot<string>(clock);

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
    public async Task InfiniteTimeout_DoesNotArmTimerAndCompletesNormally()
    {
        var clock = new FakeTimeProvider();
        using var slot = new FifoRequestSlot<string>(clock);

        slot.Begin(Timeout.InfiniteTimeSpan, CancellationToken.None);
        ValueTask<string> wait = slot.WaitAsync();

        clock.Advance(TimeSpan.FromDays(100));
        slot.Outcome.Should().Be(FifoSlotOutcome.Pending);
        slot.IsTimedOut.Should().BeFalse();

        slot.TrySetResult("ok").Should().BeTrue();
        (await wait).Should().Be("ok");
        slot.End().Should().Be(FifoSlotOutcome.Completed);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(-1000)]
    [InlineData(4294967295)]
    public void ValidateTimeout_And_Begin_WithInvalidMilliseconds_ThrowArgumentOutOfRange(long milliseconds)
    {
        var invalid = TimeSpan.FromMilliseconds(milliseconds);
        using var slot = new FifoRequestSlot<string>(new FakeTimeProvider());

        Assert.Throws<ArgumentOutOfRangeException>(() => FifoRequestSlot<string>.ValidateTimeout(invalid));
        Assert.Throws<ArgumentOutOfRangeException>(() => slot.Begin(invalid));
    }

    [Fact]
    public void ValidateTimeout_BoundaryValues_BehaveAsExpected()
    {
        FifoRequestSlot<string>.ValidateTimeout(TimeSpan.Zero);
        FifoRequestSlot<string>.ValidateTimeout(Timeout.InfiniteTimeSpan);
        FifoRequestSlot<string>.ValidateTimeout(TimeSpan.FromMilliseconds(uint.MaxValue - 1));

        Assert.Throws<ArgumentOutOfRangeException>(() => FifoRequestSlot<string>.ValidateTimeout(TimeSpan.FromTicks(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => FifoRequestSlot<string>.ValidateTimeout(TimeSpan.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => FifoRequestSlot<string>.ValidateTimeout(TimeSpan.MinValue));
    }

    [Fact]
    public async Task Dispose_WhilePending_FaultsWaiterAndRejectsSubsequentBegin()
    {
        var clock = new FakeTimeProvider();
        var slot = new FifoRequestSlot<string>(clock);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        Task<string> waitTask = slot.WaitAsync().AsTask();

        slot.Dispose();
        slot.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => waitTask);
        slot.End().Should().Be(FifoSlotOutcome.Faulted);

        Assert.Throws<ObjectDisposedException>(() => slot.Begin(TimeSpan.FromSeconds(1)));
    }

    private sealed class CapturingTimeProvider(TimeProvider inner) : TimeProvider
    {
        public List<CapturingTimer> Timers { get; } = [];
        public override long TimestampFrequency => inner.TimestampFrequency;
        public override long GetTimestamp() => inner.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var wrapper = new CapturingTimer(inner.CreateTimer(callback, state, dueTime, period), callback, state);
            Timers.Add(wrapper);
            return wrapper;
        }
    }

    private sealed class CapturingTimer(ITimer inner, TimerCallback callback, object? state) : ITimer
    {
        public void InvokeCapturedCallback() => callback(state);
        public bool Change(TimeSpan dueTime, TimeSpan period) => inner.Change(dueTime, period);
        public void Dispose() => inner.Dispose();
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
