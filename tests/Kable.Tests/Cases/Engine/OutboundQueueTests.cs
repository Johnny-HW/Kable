namespace Kable.Tests.Cases.Engine;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Common.Testing.Async;
using Common.Testing.Traits;
using Kable.Engine.Outbound;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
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
        queue.TryEnqueueUrgent(u1).ShouldBeTrue();
        queue.TryEnqueueUrgent(u2).ShouldBeTrue();

        queue.TryDequeue(out var c1).ShouldBeTrue();
        c1.Message.ShouldBe("U1");
        queue.TryDequeue(out var c2).ShouldBeTrue();
        c2.Message.ShouldBe("U2");
        queue.TryDequeue(out var c3).ShouldBeTrue();
        c3.Message.ShouldBe("N1");
        queue.TryDequeue(out var c4).ShouldBeTrue();
        c4.Message.ShouldBe("N2");
        queue.TryDequeue(out _).ShouldBeFalse();

        foreach (var cmd in new[] { c1, c2, c3, c4 })
        {
            cmd.TrySetResult(true).ShouldBeTrue();
            (await cmd.CompletionValueTask).ShouldBeTrue();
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
        queue.TryEnqueueNormal(c3).ShouldBeFalse();

        using var cts = new CancellationTokenSource();
        var blockedWrite = queue.EnqueueNormalAsync(c3, cts.Token).AsTask();
        await Task.Yield();
        blockedWrite.IsCompleted.ShouldBeFalse();

        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => blockedWrite);

        // Slot must still be intact for another writer once one item is dequeued.
        queue.TryDequeueNormal(out var d1).ShouldBeTrue();
        await queue.EnqueueNormalAsync(c3);
        queue.TryDequeueNormal(out var d2).ShouldBeTrue();
        queue.TryDequeueNormal(out var d3).ShouldBeTrue();

        foreach (var cmd in new[] { d1, d2, d3 })
        {
            cmd.TrySetResult(true).ShouldBeTrue();
            (await cmd.CompletionValueTask).ShouldBeTrue();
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
            await Should.ThrowAsync<OperationCanceledException>(() => canceledWait);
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
            if (cmd.IsUrgent) queue.TryEnqueueUrgent(cmd).ShouldBeTrue();
            else await queue.EnqueueNormalAsync(cmd, readerCts.Token);
            (await cmd.CompletionValueTask).ShouldBeTrue();
        }

        queue.Complete();
        await readerTask;

        consumed.Count.ShouldBe(totalOps);
    }

    [Fact]
    public async Task CompleteAndDrainAll_FailsPendingItemsAndWakesBlockedWriters()
    {
        using var queue = new OutboundQueue<string>(capacity: 1);
        var n1 = OutboundCommand<string>.Rent("N1", isUrgent: false);
        var u1 = OutboundCommand<string>.Rent("U1", isUrgent: true);
        var blockedCmd = OutboundCommand<string>.Rent("N2", isUrgent: false);

        await queue.EnqueueNormalAsync(n1);
        queue.TryEnqueueUrgent(u1).ShouldBeTrue();

        // Reader has not drained yet; third normal command blocks on capacity=1.
        var blockedWriter = queue.EnqueueNormalAsync(blockedCmd).AsTask();
        await Task.Yield();
        blockedWriter.IsCompleted.ShouldBeFalse();

        var reason = new InvalidOperationException("link-down");
        queue.Complete(reason);

        // Blocked writer wakes cleanly with ChannelClosedException.
        await Should.ThrowAsync<ChannelClosedException>(() => blockedWriter);
        blockedCmd.ReleaseUnqueued();

        // Subsequent enqueues fail immediately.
        var postCmd = OutboundCommand<string>.Rent("N3", isUrgent: false);
        queue.TryEnqueueNormal(postCmd).ShouldBeFalse();
        queue.TryEnqueueUrgent(postCmd).ShouldBeFalse();
        await Should.ThrowAsync<ChannelClosedException>(() => queue.EnqueueNormalAsync(postCmd).AsTask());
        postCmd.ReleaseUnqueued();

        // WaitToReadAsync returns true while items remain after Complete().
        (await queue.WaitToReadAsync()).ShouldBeTrue();

        // DrainAll fails all queued items across both lanes and releases normal slots.
        queue.DrainAll(reason);
        (await queue.WaitToReadAsync()).ShouldBeFalse();

        var exUrgent = await Should.ThrowAsync<InvalidOperationException>(() => u1.CompletionValueTask.AsTask());
        var exNormal = await Should.ThrowAsync<InvalidOperationException>(() => n1.CompletionValueTask.AsTask());
        exUrgent.ShouldBeSameAs(reason);
        exNormal.ShouldBeSameAs(reason);
    }

    [Fact]
    public async Task OutboundCommand_TwoOwnerRefCountAndPoolCapAreSafe()
    {
        // Case 1: Complete BEFORE awaiting (must not reset _core before GetResult).
        var preCompleted = OutboundCommand<string>.Rent("pre", isUrgent: false);
        preCompleted.TrySetResult(true).ShouldBeTrue();
        preCompleted.TrySetResult(false).ShouldBeFalse();
        (await preCompleted.CompletionValueTask).ShouldBeTrue();

        // Case 2: Await BEFORE completing.
        var postCompleted = OutboundCommand<string>.Rent("post", isUrgent: false);
        var awaiting = new AsyncTestSignal();
        var awaitTask = Task.Run(async () =>
        {
            awaiting.Set();
            return await postCompleted.CompletionValueTask;
        });
        await awaiting.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Yield();
        postCompleted.TrySetResult(true).ShouldBeTrue();
        (await awaitTask).ShouldBeTrue();

        // Case 3: ExternalCancelCheck & TrySetCanceled.
        bool externalCanceled = false;
        using var cts = new CancellationTokenSource();
        var cancelCmd = OutboundCommand<string>.Rent("cancel", isUrgent: false, cts.Token, () => externalCanceled);
        cancelCmd.IsCanceled.ShouldBeFalse();
        externalCanceled = true;
        cancelCmd.IsCanceled.ShouldBeTrue();
        cts.Cancel();
        cancelCmd.TrySetCanceled(cts.Token).ShouldBeTrue();
        var oce = await Should.ThrowAsync<OperationCanceledException>(() => cancelCmd.CompletionValueTask.AsTask());
        oce.CancellationToken.ShouldBe(cts.Token);

        // Case 4: CreateUnpooled + CompletionTask (HeartbeatLoopAsync pattern).
        var unpooled = OutboundCommand<string>.CreateUnpooled("PING", isUrgent: false);
        var pendingPing = unpooled.CompletionTask;
        unpooled.CompletionTask.ShouldBeSameAs(pendingPing);
        pendingPing.IsCompleted.ShouldBeFalse();
        unpooled.TrySetResult(true).ShouldBeTrue();
        await pendingPing;
        pendingPing.IsCompleted.ShouldBeTrue();

        // Case 5: Pool size must never exceed 64 even if 100 concurrent commands complete.
        var burst = new OutboundCommand<string>[100];
        for (int i = 0; i < burst.Length; i++)
        {
            burst[i] = OutboundCommand<string>.Rent($"M{i}", isUrgent: false);
        }
        for (int i = 0; i < burst.Length; i++)
        {
            burst[i].TrySetResult(true);
            (await burst[i].CompletionValueTask).ShouldBeTrue();
        }

        OutboundCommand<string>.PoolCount.ShouldBeInRange(1, 64);
    }
}
