namespace Kable.Tests.Cases.Engine;

using System;
using System.Buffers;
using System.IO;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Codecs;
using Kable.Core;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Observability;
using Kable.Tests.Fixtures;
using Kable.Tests.Fixtures.Codecs;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class KableSessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FireAndForget_EncodeFailure_PropagatesToRequestAsync(bool useCid)
    {
        var factory = new TestMemoryConnectionFactory();
        var codec = new FailingEncodeCodec(useCid, new ArgumentException("bad frame"));
        await using var session = new KableSession<string>(factory, codec);
        await session.StartAsync();

        string request = useCid ? "10:REQ" : "REQ";
        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            session.RequestAsync<string>(request, TimeSpan.FromSeconds(5)).AsTask());

        ex.Message.Should().Be("bad frame");
        await WaitUntilDisconnectedAsync(session);
        session.IsConnected.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FireAndForget_FlushFailure_PropagatesDeviceDisconnectedException(bool useCid)
    {
        var inner = new TestMemoryConnectionContext();
        var failingOutput = new FailingFlushPipeWriter(inner.Output, new IOException("pipe broken"));
        var context = new DelegatingConnectionContext(inner, failingOutput);
        IProtocolCodec<string> codec = useCid ? new CorrelationIdLineCodec() : new AsciiLineCodec();
        await using var session = new KableSession<string>(new SingleContextFactory(context), codec);
        await session.StartAsync();

        string request = useCid ? "20:REQ" : "REQ";
        await Assert.ThrowsAsync<DeviceDisconnectedException>(() =>
            session.RequestAsync<string>(request, TimeSpan.FromSeconds(5)).AsTask());

        await WaitUntilDisconnectedAsync(session);
        session.IsConnected.Should().BeFalse();
    }

    [Fact]
    public async Task Fifo_FireAndForget_InvalidResponseTypeAfterSend_DoesNotCloseSession()
    {
        var factory = new TestMemoryConnectionFactory();
        await using var session = new KableSession<string>(factory, new AsciiLineCodec());
        await session.StartAsync();

        var first = session.RequestAsync<int>("REQ_1", TimeSpan.FromSeconds(5)).AsTask();
        await ReadTransmittedAsync(factory);
        await factory.Context.WriteAsciiLineAsync("NOT_AN_INT");
        await Assert.ThrowsAsync<InvalidCastException>(() => first);
        session.IsConnected.Should().BeTrue();

        var second = session.RequestAsync<string>("REQ_2", TimeSpan.FromSeconds(5)).AsTask();
        await ReadTransmittedAsync(factory);
        await factory.Context.WriteAsciiLineAsync("OK_2");
        (await second).Should().Be("OK_2");
        session.IsConnected.Should().BeTrue();
    }

    [Fact]
    public async Task CidPooledRequests_HandleOutOfOrderReplies_AndRepeatedReuse()
    {
        var factory = new TestMemoryConnectionFactory();
        await using var session = new KableSession<string>(factory, new CorrelationIdLineCodec());
        await session.StartAsync();

        const int count = 16;
        var tasks = new Task<string>[count];
        for (int i = 0; i < count; i++)
        {
            tasks[i] = session.RequestAsync<string>($"{i}:CMD_{i}", TimeSpan.FromSeconds(5)).AsTask();
        }

        for (int i = count - 1; i >= 0; i--)
        {
            await factory.Context.WriteAsciiLineAsync($"{i}:RESP_{i}");
        }

        string[] responses = await Task.WhenAll(tasks);
        for (int i = 0; i < count; i++)
        {
            responses[i].Should().Be($"{i}:RESP_{i}");
        }

        for (int iter = 0; iter < 50; iter++)
        {
            Task<string> reuseTask = session.RequestAsync<string>($"99:ITER_{iter}", TimeSpan.FromSeconds(5)).AsTask();
            await factory.Context.WriteAsciiLineAsync($"99:ACK_{iter}");
            (await reuseTask).Should().Be($"99:ACK_{iter}");
        }

        session.IsConnected.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CidPooledRequest_Timeout_DoesNotCloseSession_AndAllowsSubsequentRequests(bool withObserver)
    {
        var factory = new TestMemoryConnectionFactory();
        var clock = new FakeTimeProvider();
        var heartbeat = new HeartbeatOptions<string>(TimeSpan.FromHours(1), TimeSpan.FromHours(2), () => "0:PING", timeProvider: clock);
        ICommObserver? observer = withObserver ? new CommObserver() : null;
        await using var session = new KableSession<string>(factory, new CorrelationIdLineCodec(), observer, heartbeat);
        await session.StartAsync();

        Task<string> timedOut = session.RequestAsync<string>("1:SLOW", TimeSpan.FromSeconds(1)).AsTask();
        await ReadTransmittedAsync(factory);
        clock.Advance(TimeSpan.FromSeconds(2));

        await Assert.ThrowsAsync<DeviceTimeoutException>(() => timedOut.WaitAsync(TimeSpan.FromSeconds(5)));
        session.IsConnected.Should().BeTrue();

        Task<string> next = session.RequestAsync<string>("1:RECOVERED", TimeSpan.FromSeconds(5)).AsTask();
        await ReadTransmittedAsync(factory);
        await factory.Context.WriteAsciiLineAsync("1:OK");
        (await next.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be("1:OK");
        session.IsConnected.Should().BeTrue();
    }

    private static async Task ReadTransmittedAsync(TestMemoryConnectionFactory factory)
    {
        var read = await factory.Context.RemoteRead.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(read.Buffer.IsEmpty);
        factory.Context.RemoteRead.AdvanceTo(read.Buffer.End);
    }

    private static async Task WaitUntilDisconnectedAsync(KableSession<string> session)
    {
        for (int i = 0; i < 50 && session.IsConnected; i++)
        {
            await Task.Delay(10);
        }
    }

    private sealed class FailingEncodeCodec(bool supportsCid, Exception error) : IProtocolCodec<string>
    {
        private readonly CorrelationIdLineCodec _cid = new();
        private readonly AsciiLineCodec _fifo = new();

        public bool SupportsCorrelationId => supportsCid;
        public bool TryDecode(ref ReadOnlySequence<byte> buffer, out string message) =>
            supportsCid ? _cid.TryDecode(ref buffer, out message) : _fifo.TryDecode(ref buffer, out message);
        public void Encode(string message, IBufferWriter<byte> output) => throw error;
        public string? ExtractCorrelationId(string message) => supportsCid ? _cid.ExtractCorrelationId(message) : null;
        public bool IsAutonomousMessage(string message) => false;
    }

    private sealed class FailingFlushPipeWriter(PipeWriter inner, Exception error) : PipeWriter
    {
        public override void Advance(int bytes) => inner.Advance(bytes);
        public override Memory<byte> GetMemory(int sizeHint = 0) => inner.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => inner.GetSpan(sizeHint);
        public override void CancelPendingFlush() => inner.CancelPendingFlush();
        public override void Complete(Exception? exception = null) => inner.Complete(exception);
        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromException<FlushResult>(error);
    }

    private sealed class DelegatingConnectionContext(IConnectionContext inner, PipeWriter output) : IConnectionContext
    {
        public string ConnectionId => inner.ConnectionId;
        public string EndpointDescription => inner.EndpointDescription;
        public PipeReader Input => inner.Input;
        public PipeWriter Output => output;
        public CancellationToken ConnectionClosed => inner.ConnectionClosed;
        public void Abort(string reason) => inner.Abort(reason);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class SingleContextFactory(IConnectionContext context) : IConnectionFactory
    {
        public ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default) => new(context);
    }
}
