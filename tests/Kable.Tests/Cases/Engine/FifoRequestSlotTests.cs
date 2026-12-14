namespace Kable.Tests.Cases.Engine;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Engine.Messaging;
using Kable.Engine.Outbound;
using Kable.Exceptions;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class FifoRequestSlotTests
{
    private static FifoRequestSlot<string> CreateSlot(out FakeTimeProvider clock)
    {
        clock = new FakeTimeProvider();
        return new FifoRequestSlot<string>(clock);
    }

    [Fact]
    public async Task Reuse_10000Iterations_CompletesWithoutCorruptingState()
    {
        using var slot = new FifoRequestSlot<int>(new FakeTimeProvider());
        for (int i = 0; i < 10_000; i++)
        {
            slot.Begin(TimeSpan.FromSeconds(1), CancellationToken.None);
            try
            {
                ValueTask<int> wait = (i & 1) == 0 ? default : slot.WaitAsync();
                slot.TrySetResult(i).ShouldBeTrue();
                (await ((i & 1) == 0 ? slot.WaitAsync() : wait)).ShouldBe(i);
            }
            finally { slot.End().ShouldBe(FifoSlotOutcome.Completed); }
        }
    }

    [Fact]
    public async Task Timeout_WithFakeTimeProvider_SetsTimedOutOutcomeAndThrowsTimeoutException()
    {
        using var slot = CreateSlot(out var clock);
        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        Task<string> waitTask = slot.WaitAsync().AsTask();
        clock.Advance(TimeSpan.FromSeconds(4));
        waitTask.IsCompleted.ShouldBeFalse();
        slot.IsTimedOut.ShouldBeFalse();
        slot.Outcome.ShouldBe(FifoSlotOutcome.Pending);
        clock.Advance(TimeSpan.FromSeconds(1));
        await Should.ThrowAsync<TimeoutException>(() => waitTask);
        slot.IsTimedOut.ShouldBeTrue();
        slot.IsCanceled.ShouldBeFalse();
        slot.TrySetResult("late").ShouldBeFalse();
        slot.End().ShouldBe(FifoSlotOutcome.TimedOut);
    }

    [Fact]
    public async Task StaleTimerCallback_FromPreviousGeneration_DoesNotTimeoutNextGeneration()
    {
        var provider = new CapturingTimeProvider(new FakeTimeProvider());
        using var slot = new FifoRequestSlot<string>(provider);
        slot.Begin(TimeSpan.FromMilliseconds(100), CancellationToken.None);
        var timer = provider.Timers.ShouldHaveSingleItem();
        slot.TrySetResult("gen1").ShouldBeTrue();
        (await slot.WaitAsync()).ShouldBe("gen1");
        slot.End().ShouldBe(FifoSlotOutcome.Completed);
        timer.InvokeCapturedCallback();
        slot.Outcome.ShouldBe(FifoSlotOutcome.Completed);
        slot.Begin(TimeSpan.FromMilliseconds(500), CancellationToken.None);
        ValueTask<string> gen2Wait = slot.WaitAsync();
        timer.InvokeCapturedCallback();
        slot.IsTimedOut.ShouldBeFalse();
        slot.Outcome.ShouldBe(FifoSlotOutcome.Pending);
        slot.TrySetResult("gen2").ShouldBeTrue();
        (await gen2Wait).ShouldBe("gen2");
        slot.End().ShouldBe(FifoSlotOutcome.Completed);
    }

    [Theory]
    [InlineData(true), InlineData(false)]
    public async Task CallerCancellation_SetsCallerCanceledAndDisarmsTimer(bool cancelBeforeBegin)
    {
        using var slot = CreateSlot(out var clock);
        using var cts = new CancellationTokenSource();
        if (cancelBeforeBegin) cts.Cancel();
        slot.Begin(TimeSpan.FromSeconds(10), cts.Token);

        Task<string> waitTask = slot.WaitAsync().AsTask();
        if (!cancelBeforeBegin) cts.Cancel();

        var ex = await Should.ThrowAsync<OperationCanceledException>(() => waitTask);
        ex.CancellationToken.ShouldBe(cts.Token);
        slot.IsCanceled.ShouldBeTrue();
        slot.IsTimedOut.ShouldBeFalse();
        slot.Outcome.ShouldBe(FifoSlotOutcome.CallerCanceled);
        slot.TrySetResult("late").ShouldBeFalse();
        clock.Advance(TimeSpan.FromSeconds(20));
        slot.End().ShouldBe(FifoSlotOutcome.CallerCanceled);

        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        slot.TrySetResult("after-cancel").ShouldBeTrue();
        (await slot.WaitAsync()).ShouldBe("after-cancel");
        slot.End().ShouldBe(FifoSlotOutcome.Completed);
    }

    [Fact]
    public async Task TryFail_DuringAndBeforeWait_SetsFaultedAndPropagatesException()
    {
        using var slot = CreateSlot(out _);
        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        Task<string> waitTask = slot.WaitAsync().AsTask();
        var disconnectEx = new DeviceDisconnectedException("transport lost");
        slot.TryFail(disconnectEx).ShouldBeTrue();
        slot.TrySetResult("too-late").ShouldBeFalse();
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
        using var slot = CreateSlot(out _);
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
    public async Task InfiniteTimeout_DoesNotArmTimerAndCompletesNormally()
    {
        using var slot = CreateSlot(out var clock);
        slot.Begin(Timeout.InfiniteTimeSpan, CancellationToken.None);
        ValueTask<string> wait = slot.WaitAsync();
        clock.Advance(TimeSpan.FromDays(100));
        slot.Outcome.ShouldBe(FifoSlotOutcome.Pending);
        slot.IsTimedOut.ShouldBeFalse();
        slot.TrySetResult("ok").ShouldBeTrue();
        (await wait).ShouldBe("ok");
        slot.End().ShouldBe(FifoSlotOutcome.Completed);
    }

    public static TheoryData<TimeSpan> InvalidTimeoutCases() => new()
    {
        TimeSpan.FromMilliseconds(-2),
        TimeSpan.FromMilliseconds(-1000),
        TimeSpan.FromMilliseconds(4294967295),
        TimeSpan.FromTicks(-1),
        TimeSpan.MaxValue,
        TimeSpan.MinValue
    };

    [Theory]
    [MemberData(nameof(InvalidTimeoutCases))]
    public void ValidateTimeout_And_Begin_WithInvalidTimeouts_ThrowArgumentOutOfRange(TimeSpan invalid)
    {
        using var slot = CreateSlot(out _);
        Should.Throw<ArgumentOutOfRangeException>(() => FifoRequestSlot<string>.ValidateTimeout(invalid));
        Should.Throw<ArgumentOutOfRangeException>(() => slot.Begin(invalid));
    }

    public static TheoryData<TimeSpan> ValidTimeoutCases() => new()
    {
        TimeSpan.Zero,
        Timeout.InfiniteTimeSpan,
        TimeSpan.FromMilliseconds(uint.MaxValue - 1)
    };

    [Theory]
    [MemberData(nameof(ValidTimeoutCases))]
    public void ValidateTimeout_BoundaryValues_Succeed(TimeSpan valid)
        => FifoRequestSlot<string>.ValidateTimeout(valid);

    [Fact]
    public async Task Dispose_WhilePending_FaultsWaiterAndRejectsSubsequentBegin()
    {
        var slot = CreateSlot(out _);
        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        Task<string> waitTask = slot.WaitAsync().AsTask();
        slot.Dispose();
        slot.Dispose();
        await Should.ThrowAsync<ObjectDisposedException>(() => waitTask);
        slot.End().ShouldBe(FifoSlotOutcome.Faulted);
        Should.Throw<ObjectDisposedException>(() => slot.Begin(TimeSpan.FromSeconds(1)));
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task CallerCancellation_AbortAsyncOnCancel_RespectsFlag(bool abortAsync)
    {
        int insideCancel = 0;
        bool? invokedSync = null;
        var abortTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var slot = new FifoRequestSlot<string>(new FakeTimeProvider(), () =>
        {
            invokedSync = Volatile.Read(ref insideCancel) != 0;
            abortTcs.TrySetResult(true);
        });
        using var cts = new CancellationTokenSource();
        slot.Begin(TimeSpan.FromSeconds(10), cts.Token, abortAsyncOnCancel: abortAsync);
        Task<string> wait = slot.WaitAsync().AsTask();
        Volatile.Write(ref insideCancel, 1);
        cts.Cancel();
        Volatile.Write(ref insideCancel, 0);
        await Should.ThrowAsync<OperationCanceledException>(() => wait);
        slot.End().ShouldBe(FifoSlotOutcome.CallerCanceled);
        if (abortAsync)
        {
            (await abortTcs.Task.WaitAsync(TimeSpan.FromSeconds(2))).ShouldBeTrue();
            invokedSync.ShouldBe(false);
        }
        else
        {
            await Task.Yield();
            invokedSync.ShouldBeNull();
        }
    }

    [Fact]
    public void MarkSent_SetsIsSent_AndResetsOnEnd()
    {
        using var slot = CreateSlot(out _);
        slot.Begin(TimeSpan.FromSeconds(5), CancellationToken.None);
        slot.IsSent.ShouldBeFalse();
        slot.MarkSent();
        slot.IsSent.ShouldBeTrue();
        slot.End().ShouldBe(FifoSlotOutcome.Pending);
        slot.IsSent.ShouldBeFalse();
    }

    [Fact]
    public void OutboundCommand_RentFireAndForget_ReturnsToPoolAndForwardsFailures()
    {
        var sink = new TrackingFailureSink();
        OutboundCommand<FireAndForgetToken>? first = null;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var boom = new InvalidOperationException("boom");
        for (int step = 0; step < 4; step++)
        {
            var cmd = OutboundCommand<FireAndForgetToken>.RentFireAndForget(default, isUrgent: false, failureSink: sink);
            first ??= cmd;
            cmd.ShouldBeSameAs(first);
            if (step == 0) { cmd.NotifySent(); sink.SentCount.ShouldBe(1); cmd.TrySetResult(true).ShouldBeTrue(); }
            else if (step == 1) { cmd.TrySetException(boom).ShouldBeTrue(); sink.Failures.ShouldHaveSingleItem().ShouldBeSameAs(boom); }
            else if (step == 2) { cmd.TrySetCanceled(cts.Token).ShouldBeTrue(); sink.Failures.Count().ShouldBe(2); sink.Failures[1].ShouldBeOfType<OperationCanceledException>(); }
            else cmd.ReleaseUnqueued();
            OutboundCommand<FireAndForgetToken>.PoolCount.ShouldBe(1);
        }
    }

    private readonly struct FireAndForgetToken { }

    private sealed class TrackingFailureSink : IOutboundFailureSink
    {
        public int SentCount { get; private set; }
        public List<Exception> Failures { get; } = [];
        public void MarkSent() => SentCount++;
        public bool TryFail(Exception reason) { Failures.Add(reason); return true; }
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
