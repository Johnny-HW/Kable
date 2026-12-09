namespace Kable.Tests.Cases.Engine.Messaging;

using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Codecs;
using Kable.Engine;
using Kable.Engine.Messaging;
using Kable.Exceptions;
using Kable.Tests.Fixtures;
using Kable.Tests.Fixtures.Codecs;
using Kable.Tests.Infrastructure;
using Xunit;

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

        Assert.False(router.TryRoute("999:MISS"));
        Assert.True(router.TryRoute("2:SECOND"));
        Assert.True(router.TryRoute("0:ZERO"));
        Assert.True(router.TryRoute("1:FIRST"));

        Assert.Equal("2:SECOND", await second.Slot.WaitAsync());
        Assert.Equal("0:ZERO", await zero.Slot.WaitAsync());
        Assert.Equal("1:FIRST", await first.Slot.WaitAsync());

        Assert.Equal(FifoSlotOutcome.Completed, router.ReleaseNumericCid(0UL, zero));
        Assert.Equal(FifoSlotOutcome.Completed, router.ReleaseNumericCid(1UL, first));
        Assert.Equal(FifoSlotOutcome.Completed, router.ReleaseNumericCid(1UL, first));
        Assert.Equal(FifoSlotOutcome.Completed, router.ReleaseNumericCid(2UL, second));
        Assert.Equal(0, codec.StringExtractCallCount);
    }

    [Fact]
    public void ResponseRouter_NumericCid_DuplicateKey_ThrowsAndPreservesCurrentOwner()
    {
        var codec = new NumericLineCodec(throwOnStringExtract: true);
        using var router = new ResponseRouter<string>(codec);

        var first = router.ReserveNumericCid(42UL, TimeSpan.FromSeconds(5), default);
        Assert.Throws<InvalidOperationException>(() => router.ReserveNumericCid(42UL, TimeSpan.FromSeconds(5), default));

        router.ReleaseNumericCid(42UL, first);
        var second = router.ReserveNumericCid(42UL, TimeSpan.FromSeconds(5), default);
        Assert.Same(first.Slot, second.Slot);
        Assert.NotEqual(first.Generation, second.Generation);

        // Stale owner must not remove the new reservation.
        router.ReleaseNumericCid(42UL, first);
        Assert.Throws<InvalidOperationException>(() => router.ReserveNumericCid(42UL, TimeSpan.FromSeconds(5), default));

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
        await Assert.ThrowsAsync<TimeoutException>(() => timedOut.Slot.WaitAsync().AsTask());
        Assert.Equal(FifoSlotOutcome.TimedOut, router.ReleaseNumericCid(10UL, timedOut));

        using var cts = new CancellationTokenSource();
        var canceled = router.ReserveNumericCid(10UL, TimeSpan.FromSeconds(5), cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled.Slot.WaitAsync().AsTask());
        Assert.Equal(FifoSlotOutcome.CallerCanceled, router.ReleaseNumericCid(10UL, canceled));

        var reused = router.ReserveNumericCid(10UL, TimeSpan.FromSeconds(5), default);
        Assert.True(router.TryRoute("10:OK"));
        Assert.Equal("10:OK", await reused.Slot.WaitAsync());
        Assert.Equal(FifoSlotOutcome.Completed, router.ReleaseNumericCid(10UL, reused));
    }

    [Fact]
    public async Task ResponseRouter_NumericCid_FailAll_FaultsPendingAndFutureReservations()
    {
        var codec = new NumericLineCodec(throwOnStringExtract: true);
        using var router = new ResponseRouter<string>(codec);

        var pending = router.ReserveNumericCid(77UL, TimeSpan.FromSeconds(5), default);
        var reason = new IOException("closed");
        router.FailAll(reason);

        Assert.Same(reason, await Assert.ThrowsAsync<IOException>(() => pending.Slot.WaitAsync().AsTask()));
        Assert.Equal(FifoSlotOutcome.Faulted, router.ReleaseNumericCid(77UL, pending));

        var future = router.ReserveNumericCid(88UL, TimeSpan.FromSeconds(5), default);
        Assert.Same(reason, await Assert.ThrowsAsync<IOException>(() => future.Slot.WaitAsync().AsTask()));
        Assert.Equal(FifoSlotOutcome.Faulted, router.ReleaseNumericCid(88UL, future));
    }

    [Fact]
    public async Task ResponseRouter_NumericCid_FallsBackToStringCid_WhenTryExtractReturnsFalse()
    {
        var codec = new NumericLineCodec(throwOnStringExtract: false);
        using var router = new ResponseRouter<string>(codec);

        var stringPending = router.ReserveCid("STR1", TimeSpan.FromSeconds(5), default);
        Assert.True(router.TryRoute("STR1:FALLBACK"));
        Assert.Equal("STR1:FALLBACK", await stringPending.Slot.WaitAsync());
        Assert.Equal(FifoSlotOutcome.Completed, router.ReleaseCid("STR1", stringPending));
        Assert.Equal(1, codec.StringExtractCallCount);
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
        (await fast).Should().Be("102:R_FAST");
        slow.IsCompleted.Should().BeFalse();

        await factory.Context.WriteAsciiLineAsync("103:R_MID");
        (await mid).Should().Be("103:R_MID");

        await factory.Context.WriteAsciiLineAsync("101:R_SLOW");
        (await slow).Should().Be("101:R_SLOW");
        Assert.Equal(0, codec.StringExtractCallCount);
    }

    [Fact]
    public async Task Session_NumericCid_TimeoutAndCancel_CleansUpAndKeepsSessionConnected()
    {
        var factory = new TestMemoryConnectionFactory();
        var codec = new NumericLineCodec(throwOnStringExtract: true);
        await using var session = new KableSession<string>(factory, codec);
        await session.StartAsync();

        Func<Task> actTimeout = async () => await session.RequestAsync<string>("201:TIMEOUT", TimeSpan.FromMilliseconds(30));
        await actTimeout.Should().ThrowAsync<DeviceTimeoutException>();
        session.IsConnected.Should().BeTrue();

        using var cts = new CancellationTokenSource();
        var canceledTask = session.RequestAsync<string>("202:CANCEL", TimeSpan.FromSeconds(5), cts.Token).AsTask();
        await ReadTransmittedAsync(factory);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledTask);
        session.IsConnected.Should().BeTrue();

        var reused1 = session.RequestAsync<string>("201:REUSE", TimeSpan.FromSeconds(5));
        var reused2 = session.RequestAsync<string>("202:REUSE", TimeSpan.FromSeconds(5));
        await factory.Context.WriteAsciiLineAsync("202:OK2");
        await factory.Context.WriteAsciiLineAsync("201:OK1");

        (await reused1).Should().Be("201:OK1");
        (await reused2).Should().Be("202:OK2");
        Assert.Equal(0, codec.StringExtractCallCount);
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
        await act.Should().ThrowAsync<DeviceDisconnectedException>();
        Assert.Equal(0, codec.StringExtractCallCount);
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
        (await stringReq).Should().Be("STR1:RESP");
        Assert.Equal(2, codec.StringExtractCallCount);

        var fifoFactory = new TestMemoryConnectionFactory();
        var fifoCodec = new NumericLineCodec(throwOnStringExtract: true, supportsCid: false);
        await using var fifoSession = new KableSession<string>(fifoFactory, fifoCodec);
        await fifoSession.StartAsync();

        var fifoReq = fifoSession.RequestAsync<string>("123:FIFO_REQ", TimeSpan.FromSeconds(5));
        await fifoFactory.Context.WriteAsciiLineAsync("123:FIFO_RESP");
        (await fifoReq).Should().Be("123:FIFO_RESP");
        Assert.Equal(0, fifoCodec.StringExtractCallCount);
    }

    [Fact]
    public void NumericCid_TryExtractCorrelationKey_IsZeroAllocation()
    {
        var codec = new NumericLineCodec(throwOnStringExtract: true);
        ulong extracted = 0;

        AllocationAssert.AssertZeroAllocation(() =>
        {
            Assert.True(codec.TryExtractCorrelationKey("123456:PAYLOAD", out extracted));
        });

        Assert.Equal(123456UL, extracted);
        Assert.Equal(0, codec.StringExtractCallCount);
    }

    private static async Task ReadTransmittedAsync(TestMemoryConnectionFactory factory)
    {
        var read = await factory.Context.RemoteRead.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(read.Buffer.IsEmpty);
        factory.Context.RemoteRead.AdvanceTo(read.Buffer.End);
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
