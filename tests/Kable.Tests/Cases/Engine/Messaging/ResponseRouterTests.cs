namespace Kable.Tests.Cases.Engine.Messaging;

using System;
using System.IO;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Engine.Messaging;
using Kable.Tests.Fixtures.Codecs;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ResponseRouterTests
{
    [Fact]
    public async Task Fifo_routes_one_reply_and_fails_pending_and_future_reservations_on_disconnect()
    {
        using var router = new ResponseRouter<string>(new AsciiLineCodec());
        await router.WaitForFifoAsync(default);
        var first = router.BeginFifo(TimeSpan.FromSeconds(5), default);
        router.TryRoute("reply").ShouldBeTrue();
        (await first.WaitAsync()).ShouldBe("reply");
        router.TryRoute("unsolicited").ShouldBeFalse();
        router.EndFifo();
        var pending = router.ReserveCid("one", TimeSpan.FromSeconds(5), default);
        var reason = new IOException("closed");
        router.FailAll(reason);
        (await Should.ThrowAsync<IOException>(() => pending.Slot.WaitAsync().AsTask())).ShouldBeSameAs(reason);
        router.ReleaseCid("one", pending).ShouldBe(FifoSlotOutcome.Faulted);
        var future = router.ReserveCid("two", TimeSpan.FromSeconds(5), default);
        (await Should.ThrowAsync<IOException>(() => future.Slot.WaitAsync().AsTask())).ShouldBeSameAs(reason);
        router.ReleaseCid("two", future).ShouldBe(FifoSlotOutcome.Faulted);
    }

    [Fact]
    public void Old_cid_owner_cannot_remove_a_new_reservation()
    {
        using var router = new ResponseRouter<string>(new CorrelationIdLineCodec());
        var first = router.ReserveCid("cid", TimeSpan.FromSeconds(5), default);
        Should.Throw<InvalidOperationException>(() => router.ReserveCid("cid", TimeSpan.FromSeconds(5), default));
        router.ReleaseCid("cid", first);
        var second = router.ReserveCid("cid", TimeSpan.FromSeconds(5), default);
        second.Slot.ShouldBeSameAs(first.Slot);
        second.Generation.ShouldNotBe(first.Generation);
        router.ReleaseCid("cid", first);
        Should.Throw<InvalidOperationException>(() => router.ReserveCid("cid", TimeSpan.FromSeconds(5), default));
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
        router.TryRoute("unknown:MISS").ShouldBeFalse();
        router.TryRoute("2:SECOND").ShouldBeTrue();
        router.TryRoute("1:FIRST").ShouldBeTrue();
        (await second.Slot.WaitAsync()).ShouldBe("2:SECOND");
        (await first.Slot.WaitAsync()).ShouldBe("1:FIRST");
        router.ReleaseCid("1", first).ShouldBe(FifoSlotOutcome.Completed);
        router.ReleaseCid("1", first).ShouldBe(FifoSlotOutcome.Completed);
        router.ReleaseCid("2", second).ShouldBe(FifoSlotOutcome.Completed);
    }
}
