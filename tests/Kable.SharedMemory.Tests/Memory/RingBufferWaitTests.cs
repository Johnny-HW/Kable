namespace Kable.SharedMemory.Tests.Memory;

using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public class RingBufferWaitTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingWait_IsNonBlocking_AndResumesWhenConditionBecomesReady(bool space)
    {
        using var pair = new RingBufferPair();
        pair.Prepare(space);
        Task<bool> wait = pair.WaitAsync(space).AsTask();
        wait.IsCompleted.ShouldBeFalse();
        pair.Signal(space);
        (await wait.WaitAsync(TimeSpan.FromSeconds(5))).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadyCondition_WaitAsync_CompletesSynchronously(bool space)
    {
        using var pair = new RingBufferPair();
        if (!space) pair.Signal(false);
        ValueTask<bool> wait = pair.WaitAsync(space);
        wait.IsCompletedSuccessfully.ShouldBeTrue();
        (await wait).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 25)]
    [InlineData(true, 25)]
    public async Task UnreadyCondition_WithTimeout_TimesOut(bool space, int timeout)
    {
        using var pair = new RingBufferPair();
        pair.Prepare(space);
        (await pair.WaitAsync(space, timeout).AsTask().WaitAsync(TimeSpan.FromSeconds(5))).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleSignal_WhenConsumed_DoesNotReportReadiness(bool space)
    {
        using var pair = new RingBufferPair();
        pair.Prepare(space);
        pair.Signal(space);
        if (space) pair.Writer.Write(new byte[] { 7 });
        else pair.Reader.Read(new byte[1]);
        (await pair.WaitAsync(space, 25).AsTask().WaitAsync(TimeSpan.FromSeconds(5))).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidTimeout_NegativeNonInfinite_IsRejected(bool space)
    {
        using var pair = new RingBufferPair();
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => pair.WaitAsync(space, -2).AsTask());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreCanceledToken_WhenReady_IsPreserved(bool space)
    {
        using var pair = new RingBufferPair();
        if (!space) pair.Signal(false);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var error = await Should.ThrowAsync<OperationCanceledException>(
            () => pair.WaitAsync(space, ct: cancellation.Token).AsTask());
        error.CancellationToken.ShouldBe(cancellation.Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelPendingWait_WhenCanceled_DoesNotConsumeNextPublication(bool space)
    {
        using var pair = new RingBufferPair();
        pair.Prepare(space);
        using var cancellation = new CancellationTokenSource();
        Task<bool> wait = pair.WaitAsync(space, ct: cancellation.Token).AsTask();
        cancellation.Cancel();
        var error = await Should.ThrowAsync<OperationCanceledException>(
            () => wait.WaitAsync(TimeSpan.FromSeconds(5)));
        error.CancellationToken.ShouldBe(cancellation.Token);
        Task<bool> next = pair.WaitAsync(space).AsTask();
        next.IsCompleted.ShouldBeFalse();
        pair.Signal(space);
        (await next.WaitAsync(TimeSpan.FromSeconds(5))).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentWait_OnSameDirection_IsRejected(bool space)
    {
        using var pair = new RingBufferPair();
        pair.Prepare(space);
        Task<bool> first = pair.WaitAsync(space).AsTask();
        await Should.ThrowAsync<InvalidOperationException>(() => pair.WaitAsync(space).AsTask());
        pair.ClosePeer(space);
        (await first.WaitAsync(TimeSpan.FromSeconds(5))).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task PeerCloseOrLocalDispose_WakesPendingAndFutureWaits(bool space, bool localDispose)
    {
        using var pair = new RingBufferPair();
        pair.Prepare(space);
        Task<bool> wait = pair.WaitAsync(space).AsTask();
        if (localDispose) pair.DisposeWaiter(space);
        else pair.ClosePeer(space);
        (await wait.WaitAsync(TimeSpan.FromSeconds(5))).ShouldBeTrue();
        (await pair.WaitAsync(space)).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Timeout_ThenNewWait_DoesNotLeaveEventConsumer(bool space)
    {
        using var pair = new RingBufferPair();
        pair.Prepare(space);
        (await pair.WaitAsync(space, 10)).ShouldBeFalse();
        Task<bool> next = pair.WaitAsync(space).AsTask();
        pair.Signal(space);
        (await next.WaitAsync(TimeSpan.FromSeconds(5))).ShouldBeTrue();
    }
}
