namespace Kable.Tests.Cases.Engine.Messaging;

using System;
using System.IO;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Engine.Messaging;
using Kable.Tests.Fixtures.Codecs;
using Xunit;

public sealed class ResponseRouterTests
{
    [Fact]
    public async Task Fifo_routes_one_reply_and_fails_pending_and_future_reservations_on_disconnect()
    {
        using var router = new ResponseRouter<string>(new AsciiLineCodec());
        await router.WaitForFifoAsync(default);
        var first = router.BeginFifo(TimeSpan.FromSeconds(5), default);
        Assert.True(router.TryRoute("reply"));
        Assert.Equal("reply", await first.WaitAsync());
        Assert.False(router.TryRoute("unsolicited"));
        router.EndFifo();
        var pending = router.ReserveCid("one", TimeSpan.FromSeconds(5), default);
        var reason = new IOException("closed");
        router.FailAll(reason);
        Assert.Same(reason, await Assert.ThrowsAsync<IOException>(() => pending.Slot.WaitAsync().AsTask()));
        Assert.Equal(FifoSlotOutcome.Faulted, router.ReleaseCid("one", pending));
        var future = router.ReserveCid("two", TimeSpan.FromSeconds(5), default);
        Assert.Same(reason, await Assert.ThrowsAsync<IOException>(() => future.Slot.WaitAsync().AsTask()));
        Assert.Equal(FifoSlotOutcome.Faulted, router.ReleaseCid("two", future));
    }

    [Fact]
    public void Old_cid_owner_cannot_remove_a_new_reservation()
    {
        using var router = new ResponseRouter<string>(new CorrelationIdLineCodec());
        var first = router.ReserveCid("cid", TimeSpan.FromSeconds(5), default);
        Assert.Throws<InvalidOperationException>(() => router.ReserveCid("cid", TimeSpan.FromSeconds(5), default));
        router.ReleaseCid("cid", first);
        var second = router.ReserveCid("cid", TimeSpan.FromSeconds(5), default);
        Assert.Same(first.Slot, second.Slot);
        Assert.NotEqual(first.Generation, second.Generation);
        router.ReleaseCid("cid", first);
        Assert.Throws<InvalidOperationException>(() => router.ReserveCid("cid", TimeSpan.FromSeconds(5), default));
        router.ReleaseCid("cid", second);
        var third = router.ReserveCid("cid", TimeSpan.FromSeconds(5), default);
        router.ReleaseCid("cid", third);
    }

    [Fact]
    public async Task Cid_routes_out_of_order_and_ignores_double_release()
    {
        using var router = new ResponseRouter<string>(new CorrelationIdLineCodec());
        var first = router.ReserveCid("1", TimeSpan.FromSeconds(5), default);
        var second = router.ReserveCid("2", TimeSpan.FromSeconds(5), default);
        Assert.False(router.TryRoute("unknown:MISS"));
        Assert.True(router.TryRoute("2:SECOND"));
        Assert.True(router.TryRoute("1:FIRST"));
        Assert.Equal("2:SECOND", await second.Slot.WaitAsync());
        Assert.Equal("1:FIRST", await first.Slot.WaitAsync());
        Assert.Equal(FifoSlotOutcome.Completed, router.ReleaseCid("1", first));
        Assert.Equal(FifoSlotOutcome.Completed, router.ReleaseCid("1", first));
        Assert.Equal(FifoSlotOutcome.Completed, router.ReleaseCid("2", second));
    }
}
