namespace Kable.Tests.Cases.Engine;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Kable.Engine.Outbound;
using Xunit;

public sealed class OutboundQueueTests
{
    [Fact]
    public async Task TryDequeue_PrioritizesUrgentOverNormal()
    {
        using var queue = new OutboundQueue<string>(capacity: 8);
        var n1 = OutboundCommand<string>.Rent("N1", isUrgent: false);
        var n2 = OutboundCommand<string>.Rent("N2", isUrgent: false);
        var u1 = OutboundCommand<string>.Rent("U1", isUrgent: true);
        var u2 = OutboundCommand<string>.Rent("U2", isUrgent: true);

        await queue.EnqueueNormalAsync(n1);
        await queue.EnqueueNormalAsync(n2);
        Assert.True(queue.TryEnqueueUrgent(u1));
        Assert.True(queue.TryEnqueueUrgent(u2));

        Assert.True(queue.TryDequeue(out var c1));
        Assert.Equal("U1", c1.Message);
        Assert.True(queue.TryDequeue(out var c2));
        Assert.Equal("U2", c2.Message);
        Assert.True(queue.TryDequeue(out var c3));
        Assert.Equal("N1", c3.Message);
        Assert.True(queue.TryDequeue(out var c4));
        Assert.Equal("N2", c4.Message);
        Assert.False(queue.TryDequeue(out _));

        foreach (var cmd in new[] { c1, c2, c3, c4 })
        {
            Assert.True(cmd.TrySetResult(true));
            Assert.True(await cmd.CompletionValueTask);
        }
    }

    [Fact]
    public async Task EnqueueNormalAsync_EnforcesBoundedCapacityAndCancellation()
    {
        using var queue = new OutboundQueue<string>(capacity: 2);
        var c1 = OutboundCommand<string>.Rent("1", isUrgent: false);
        var c2 = OutboundCommand<string>.Rent("2", isUrgent: false);
        var c3 = OutboundCommand<string>.Rent("3", isUrgent: false);

        await queue.EnqueueNormalAsync(c1);
        await queue.EnqueueNormalAsync(c2);
        Assert.False(queue.TryEnqueueNormal(c3));

        using var cts = new CancellationTokenSource();
        var blockedWrite = queue.EnqueueNormalAsync(c3, cts.Token).AsTask();
        await Task.Delay(25);
        Assert.False(blockedWrite.IsCompleted);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blockedWrite);

        // Slot must still be intact for another writer once one item is dequeued.
        Assert.True(queue.TryDequeueNormal(out var d1));
        await queue.EnqueueNormalAsync(c3);
        Assert.True(queue.TryDequeueNormal(out var d2));
        Assert.True(queue.TryDequeueNormal(out var d3));

        foreach (var cmd in new[] { d1, d2, d3 })
        {
            Assert.True(cmd.TrySetResult(true));
            Assert.True(await cmd.CompletionValueTask);
        }
    }

    [Fact]
    public async Task WaitToReadAsync_ReusesSingleReaderAcrossTenThousandOpsAndCancellation()
    {
        using var queue = new OutboundQueue<int>(capacity: 64);

        // Cancel a pending WaitToReadAsync first, then verify reuse continues cleanly.
        using (var cancelCts = new CancellationTokenSource())
        {
            var canceledWait = queue.WaitToReadAsync(cancelCts.Token).AsTask();
            cancelCts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledWait);
        }

        const int totalOps = 10_000;
        var consumed = new List<int>(totalOps);
        using var readerCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var readerTask = Task.Run(async () =>
        {
            while (await queue.WaitToReadAsync(readerCts.Token))
            {
                while (queue.TryDequeue(out var cmd))
                {
                    consumed.Add(cmd.Message);
                    cmd.TrySetResult(true);
                }
            }
        });

        for (int i = 0; i < totalOps; i++)
        {
            var cmd = OutboundCommand<int>.Rent(i, isUrgent: (i & 31) == 0);
            if (cmd.IsUrgent) Assert.True(queue.TryEnqueueUrgent(cmd));
            else await queue.EnqueueNormalAsync(cmd, readerCts.Token);
            Assert.True(await cmd.CompletionValueTask);
        }

        queue.Complete();
        await readerTask;

        Assert.Equal(totalOps, consumed.Count);
    }

    [Fact]
    public async Task CompleteAndDrainAll_FailsPendingItemsAndWakesBlockedWriters()
    {
        using var queue = new OutboundQueue<string>(capacity: 1);
        var n1 = OutboundCommand<string>.Rent("N1", isUrgent: false);
        var u1 = OutboundCommand<string>.Rent("U1", isUrgent: true);
        var blockedCmd = OutboundCommand<string>.Rent("N2", isUrgent: false);

        await queue.EnqueueNormalAsync(n1);
        Assert.True(queue.TryEnqueueUrgent(u1));

        // Reader has not drained yet; third normal command blocks on capacity=1.
        var blockedWriter = queue.EnqueueNormalAsync(blockedCmd).AsTask();
        await Task.Delay(25);
        Assert.False(blockedWriter.IsCompleted);

        var reason = new InvalidOperationException("link-down");
        queue.Complete(reason);

        // Blocked writer wakes cleanly with ChannelClosedException.
        await Assert.ThrowsAsync<ChannelClosedException>(() => blockedWriter);
        blockedCmd.ReleaseUnqueued();

        // Subsequent enqueues fail immediately.
        var postCmd = OutboundCommand<string>.Rent("N3", isUrgent: false);
        Assert.False(queue.TryEnqueueNormal(postCmd));
        Assert.False(queue.TryEnqueueUrgent(postCmd));
        await Assert.ThrowsAsync<ChannelClosedException>(() => queue.EnqueueNormalAsync(postCmd).AsTask());
        postCmd.ReleaseUnqueued();

        // WaitToReadAsync returns true while items remain after Complete().
        Assert.True(await queue.WaitToReadAsync());

        // DrainAll fails all queued items across both lanes and releases normal slots.
        queue.DrainAll(reason);
        Assert.False(await queue.WaitToReadAsync());

        var exUrgent = await Assert.ThrowsAsync<InvalidOperationException>(() => u1.CompletionValueTask.AsTask());
        var exNormal = await Assert.ThrowsAsync<InvalidOperationException>(() => n1.CompletionValueTask.AsTask());
        Assert.Same(reason, exUrgent);
        Assert.Same(reason, exNormal);
    }

    [Fact]
    public async Task OutboundCommand_TwoOwnerRefCountAndPoolCapAreSafe()
    {
        // Case 1: Complete BEFORE awaiting (must not reset _core before GetResult).
        var preCompleted = OutboundCommand<string>.Rent("pre", isUrgent: false);
        Assert.True(preCompleted.TrySetResult(true));
        Assert.False(preCompleted.TrySetResult(false));
        Assert.True(await preCompleted.CompletionValueTask);

        // Case 2: Await BEFORE completing.
        var postCompleted = OutboundCommand<string>.Rent("post", isUrgent: false);
        var awaitTask = Task.Run(async () => await postCompleted.CompletionValueTask);
        await Task.Delay(15);
        Assert.True(postCompleted.TrySetResult(true));
        Assert.True(await awaitTask);

        // Case 3: ExternalCancelCheck & TrySetCanceled.
        bool externalCanceled = false;
        using var cts = new CancellationTokenSource();
        var cancelCmd = OutboundCommand<string>.Rent("cancel", isUrgent: false, cts.Token, () => externalCanceled);
        Assert.False(cancelCmd.IsCanceled);
        externalCanceled = true;
        Assert.True(cancelCmd.IsCanceled);
        cts.Cancel();
        Assert.True(cancelCmd.TrySetCanceled(cts.Token));
        var oce = await Assert.ThrowsAsync<OperationCanceledException>(() => cancelCmd.CompletionValueTask.AsTask());
        Assert.Equal(cts.Token, oce.CancellationToken);

        // Case 4: CreateUnpooled + CompletionTask (HeartbeatLoopAsync pattern).
        var unpooled = OutboundCommand<string>.CreateUnpooled("PING", isUrgent: false);
        var pendingPing = unpooled.CompletionTask;
        Assert.Same(pendingPing, unpooled.CompletionTask);
        Assert.False(pendingPing.IsCompleted);
        Assert.True(unpooled.TrySetResult(true));
        await pendingPing;
        Assert.True(pendingPing.IsCompleted);

        // Case 5: Pool size must never exceed 64 even if 100 concurrent commands complete.
        var burst = new OutboundCommand<string>[100];
        for (int i = 0; i < burst.Length; i++)
        {
            burst[i] = OutboundCommand<string>.Rent($"M{i}", isUrgent: false);
        }
        for (int i = 0; i < burst.Length; i++)
        {
            burst[i].TrySetResult(true);
            Assert.True(await burst[i].CompletionValueTask);
        }

        Assert.InRange(OutboundCommand<string>.PoolCount, 1, 64);
    }
}
