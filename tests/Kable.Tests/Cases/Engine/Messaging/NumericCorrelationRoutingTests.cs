namespace Kable.Tests.Cases.Engine.Messaging;

using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Engine;
using Kable.Engine.Messaging;
using Kable.Exceptions;
using Kable.Tests.Fixtures;
using Kable.Tests.Fixtures.Codecs;
using Kable.Tests.Infrastructure;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class NumericCorrelationRoutingTests
{
    [Fact]
    public async Task ResponseRouter_NumericCid_RoutesOutOfOrder_WithoutCallingExtractCorrelationId()
    {
        var codec = new NumericLineCodec(throwOnStringExtract: true);
        using var router = new ResponseRouter<string>(codec);

        var zero = router.ReserveNumericCid(0UL, TimeSpan.FromSeconds(5), default);
        var first = router.ReserveNumericCid(1UL, TimeSpan.FromSeconds(5), default);
        var second = router.ReserveNumericCid(2UL, TimeSpan.FromSeconds(5), default);

        router.TryRoute("999:MISS").ShouldBeFalse();
        router.TryRoute("2:SECOND").ShouldBeTrue();
        router.TryRoute("0:ZERO").ShouldBeTrue();
        router.TryRoute("1:FIRST").ShouldBeTrue();

        (await second.Slot.WaitAsync()).ShouldBe("2:SECOND");
        (await zero.Slot.WaitAsync()).ShouldBe("0:ZERO");
        (await first.Slot.WaitAsync()).ShouldBe("1:FIRST");

        router.ReleaseNumericCid(0UL, zero).ShouldBe(FifoSlotOutcome.Completed);
        router.ReleaseNumericCid(1UL, first).ShouldBe(FifoSlotOutcome.Completed);
        router.ReleaseNumericCid(1UL, first).ShouldBe(FifoSlotOutcome.Completed);
        router.ReleaseNumericCid(2UL, second).ShouldBe(FifoSlotOutcome.Completed);
        codec.StringExtractCallCount.ShouldBe(0);
    }

    [Fact]
    public void ResponseRouter_NumericCid_DuplicateKey_ThrowsAndPreservesCurrentOwner()
    {
        var codec = new NumericLineCodec(throwOnStringExtract: true);
        using var router = new ResponseRouter<string>(codec);

        var first = router.ReserveNumericCid(42UL, TimeSpan.FromSeconds(5), default);
        Should.Throw<InvalidOperationException>(() => router.ReserveNumericCid(42UL, TimeSpan.FromSeconds(5), default));

        router.ReleaseNumericCid(42UL, first);
        var second = router.ReserveNumericCid(42UL, TimeSpan.FromSeconds(5), default);
        second.Slot.ShouldBeSameAs(first.Slot);
        second.Generation.ShouldNotBe(first.Generation);

        // Stale owner must not remove the new reservation.
        router.ReleaseNumericCid(42UL, first);
        Should.Throw<InvalidOperationException>(() => router.ReserveNumericCid(42UL, TimeSpan.FromSeconds(5), default));

        router.ReleaseNumericCid(42UL, second);
        var third = router.ReserveNumericCid(42UL, TimeSpan.FromSeconds(5), default);
        router.ReleaseNumericCid(42UL, third);
    }

    [Fact]
    public async Task ResponseRouter_NumericCid_TimeoutAndCancel_CleansUpAndAllowsReuse()
    {
        var codec = new NumericLineCodec(throwOnStringExtract: true);
        using var router = new ResponseRouter<string>(codec);

        var timedOut = router.ReserveNumericCid(10UL, TimeSpan.FromMilliseconds(20), default);
        await Should.ThrowAsync<TimeoutException>(() => timedOut.Slot.WaitAsync().AsTask());
        router.ReleaseNumericCid(10UL, timedOut).ShouldBe(FifoSlotOutcome.TimedOut);

        using var cts = new CancellationTokenSource();
        var canceled = router.ReserveNumericCid(10UL, TimeSpan.FromSeconds(5), cts.Token);
        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => canceled.Slot.WaitAsync().AsTask());
        router.ReleaseNumericCid(10UL, canceled).ShouldBe(FifoSlotOutcome.CallerCanceled);

        var reused = router.ReserveNumericCid(10UL, TimeSpan.FromSeconds(5), default);
        router.TryRoute("10:OK").ShouldBeTrue();
        (await reused.Slot.WaitAsync()).ShouldBe("10:OK");
        router.ReleaseNumericCid(10UL, reused).ShouldBe(FifoSlotOutcome.Completed);
    }

    [Fact]
    public async Task ResponseRouter_NumericCid_FailAll_FaultsPendingAndFutureReservations()
    {
        var codec = new NumericLineCodec(throwOnStringExtract: true);
        using var router = new ResponseRouter<string>(codec);

        var pending = router.ReserveNumericCid(77UL, TimeSpan.FromSeconds(5), default);
        var reason = new IOException("closed");
        router.FailAll(reason);

        (await Should.ThrowAsync<IOException>(() => pending.Slot.WaitAsync().AsTask())).ShouldBeSameAs(reason);
        router.ReleaseNumericCid(77UL, pending).ShouldBe(FifoSlotOutcome.Faulted);

        var future = router.ReserveNumericCid(88UL, TimeSpan.FromSeconds(5), default);
        (await Should.ThrowAsync<IOException>(() => future.Slot.WaitAsync().AsTask())).ShouldBeSameAs(reason);
        router.ReleaseNumericCid(88UL, future).ShouldBe(FifoSlotOutcome.Faulted);
    }

    [Fact]
    public async Task ResponseRouter_NumericCid_FallsBackToStringCid_WhenTryExtractReturnsFalse()
    {
        var codec = new NumericLineCodec(throwOnStringExtract: false);
        using var router = new ResponseRouter<string>(codec);

        var stringPending = router.ReserveCid("STR1", TimeSpan.FromSeconds(5), default);
        router.TryRoute("STR1:FALLBACK").ShouldBeTrue();
        (await stringPending.Slot.WaitAsync()).ShouldBe("STR1:FALLBACK");
        router.ReleaseCid("STR1", stringPending).ShouldBe(FifoSlotOutcome.Completed);
        codec.StringExtractCallCount.ShouldBe(1);
    }

    [Fact]
    public async Task Session_NumericCid_ConcurrentRequests_RouteOutOfOrder_WithoutStringCidExtraction()
    {
        var factory = new TestMemoryConnectionFactory();
        var codec = new NumericLineCodec(throwOnStringExtract: true);
        await using var session = new KableSession<string>(factory, codec);
        await session.StartAsync();

        var slow = session.RequestAsync<string>("101:SLOW", TimeSpan.FromSeconds(5));
        var fast = session.RequestAsync<string>("102:FAST", TimeSpan.FromSeconds(5));
        var mid = session.RequestAsync<string>("103:MID", TimeSpan.FromSeconds(5));

        await factory.Context.WriteAsciiLineAsync("102:R_FAST");
        (await fast).ShouldBe("102:R_FAST");
        slow.IsCompleted.ShouldBeFalse();

        await factory.Context.WriteAsciiLineAsync("103:R_MID");
        (await mid).ShouldBe("103:R_MID");

        await factory.Context.WriteAsciiLineAsync("101:R_SLOW");
        (await slow).ShouldBe("101:R_SLOW");
        codec.StringExtractCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task Session_NumericCid_TimeoutAndCancel_CleansUpAndKeepsSessionConnected()
    {
        var factory = new TestMemoryConnectionFactory();
        var codec = new NumericLineCodec(throwOnStringExtract: true);
        await using var session = new KableSession<string>(factory, codec);
        await session.StartAsync();

        Func<Task> actTimeout = async () => await session.RequestAsync<string>("201:TIMEOUT", TimeSpan.FromMilliseconds(30));
        await Should.ThrowAsync<DeviceTimeoutException>(actTimeout);
        session.IsConnected.ShouldBeTrue();

        using var cts = new CancellationTokenSource();
        var canceledTask = session.RequestAsync<string>("202:CANCEL", TimeSpan.FromSeconds(5), cts.Token).AsTask();
        await ReadTransmittedContainingAsync(factory, "202:CANCEL");
        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => canceledTask);
        session.IsConnected.ShouldBeTrue();

        var reused1 = session.RequestAsync<string>("201:REUSE", TimeSpan.FromSeconds(5));
        var reused2 = session.RequestAsync<string>("202:REUSE", TimeSpan.FromSeconds(5));
        await factory.Context.WriteAsciiLineAsync("202:OK2");
        await factory.Context.WriteAsciiLineAsync("201:OK1");

        (await reused1).ShouldBe("201:OK1");
        (await reused2).ShouldBe("202:OK2");
        codec.StringExtractCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task Session_NumericCid_Disconnect_FailsPendingRequests()
    {
        var factory = new TestMemoryConnectionFactory();
        var codec = new NumericLineCodec(throwOnStringExtract: true);
        await using var session = new KableSession<string>(factory, codec);
        await session.StartAsync();

        var pending = session.RequestAsync<string>("301:REQ", TimeSpan.FromSeconds(5)).AsTask();
        await ReadTransmittedAsync(factory);

        factory.Context.Abort("Simulated link drop");

        Func<Task> act = async () => await pending;
        await Should.ThrowAsync<DeviceDisconnectedException>(act);
        codec.StringExtractCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task Session_NumericCid_FallsBackToStringCidAndFifo_WhenNumericReturnsFalse()
    {
        var factory = new TestMemoryConnectionFactory();
        var codec = new NumericLineCodec(throwOnStringExtract: false);
        await using var session = new KableSession<string>(factory, codec);
        await session.StartAsync();

        var stringReq = session.RequestAsync<string>("STR1:REQ", TimeSpan.FromSeconds(5));
        await factory.Context.WriteAsciiLineAsync("STR1:RESP");
        (await stringReq).ShouldBe("STR1:RESP");
        codec.StringExtractCallCount.ShouldBe(2);

        var fifoFactory = new TestMemoryConnectionFactory();
        var fifoCodec = new NumericLineCodec(throwOnStringExtract: true, supportsCid: false);
        await using var fifoSession = new KableSession<string>(fifoFactory, fifoCodec);
        await fifoSession.StartAsync();

        var fifoReq = fifoSession.RequestAsync<string>("123:FIFO_REQ", TimeSpan.FromSeconds(5));
        await fifoFactory.Context.WriteAsciiLineAsync("123:FIFO_RESP");
        (await fifoReq).ShouldBe("123:FIFO_RESP");
        fifoCodec.StringExtractCallCount.ShouldBe(0);
    }

    [Fact]
    public void NumericCid_TryExtractCorrelationKey_IsZeroAllocation()
    {
        var codec = new NumericLineCodec(throwOnStringExtract: true);
        ulong extracted = 0;

        AllocationAssert.AssertZeroAllocation(() =>
        {
            codec.TryExtractCorrelationKey("123456:PAYLOAD", out extracted).ShouldBeTrue();
        });

        extracted.ShouldBe(123456UL);
        codec.StringExtractCallCount.ShouldBe(0);
    }

    private static async Task ReadTransmittedAsync(TestMemoryConnectionFactory factory)
    {
        var read = await factory.Context.RemoteRead.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        read.Buffer.IsEmpty.ShouldBeFalse();
        factory.Context.RemoteRead.AdvanceTo(read.Buffer.End);
    }

    private static async Task ReadTransmittedContainingAsync(TestMemoryConnectionFactory factory, string expectedToken)
    {
        var sb = new System.Text.StringBuilder();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!sb.ToString().Contains(expectedToken, StringComparison.Ordinal))
        {
            var read = await factory.Context.RemoteRead.ReadAsync(deadline.Token);
            read.Buffer.IsEmpty.ShouldBeFalse();
            sb.Append(System.Text.Encoding.ASCII.GetString(read.Buffer.ToArray()));
            factory.Context.RemoteRead.AdvanceTo(read.Buffer.End);
        }
    }

    private sealed class NumericLineCodec(bool throwOnStringExtract, bool supportsCid = true)
        : INumericCorrelationCodec<string>
    {
        private readonly CorrelationIdLineCodec _inner = new();
        private int _stringExtractCallCount;

        public int StringExtractCallCount => Volatile.Read(ref _stringExtractCallCount);
        public bool SupportsCorrelationId => supportsCid;

        public bool TryExtractCorrelationKey(string message, out ulong key)
        {
            int colonIdx = message.IndexOf(':');
            if (colonIdx > 0)
            {
                return ulong.TryParse(message.AsSpan(0, colonIdx), out key);
            }

            key = 0;
            return false;
        }

        public string? ExtractCorrelationId(string message)
        {
            Interlocked.Increment(ref _stringExtractCallCount);
            if (throwOnStringExtract)
            {
                throw new InvalidOperationException($"ExtractCorrelationId should not be called for '{message}'.");
            }

            return _inner.ExtractCorrelationId(message);
        }

        public bool TryDecode(ref ReadOnlySequence<byte> buffer, out string message) =>
            _inner.TryDecode(ref buffer, out message);

        public void Encode(string message, IBufferWriter<byte> output) =>
            _inner.Encode(message, output);

        public bool IsAutonomousMessage(string message) => _inner.IsAutonomousMessage(message);
    }
}
