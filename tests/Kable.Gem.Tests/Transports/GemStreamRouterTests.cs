namespace Kable.Gem.Tests.Transports;

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Routing;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class GemStreamRouterTests
{
    [Fact]
    public async Task DispatchAsync_RegisteredHandlerWithWBit_RepliesWithReturnedBody()
    {
        await using var transport = new FakeGemTransport(deviceId: 10);
        var router = new GemStreamRouter();
        router.Register(1, 1, (_, _) => Task.FromResult<SecsItem?>(SecsItem.L(SecsItem.A("MODEL"), SecsItem.A("1.0"))));

        var primary = HsmsMessage.CreateData(10, 1, 1, replyExpected: true, systemBytes: 1);
        await router.DispatchAsync(transport, primary);

        var reply = Assert.Single(transport.Replies);
        Assert.Same(primary, reply.Primary);
        Assert.NotNull(reply.Body);
        Assert.Equal("MODEL", reply.Body![0].GetString());
        Assert.Empty(transport.S9Errors);
    }

    [Fact]
    public async Task DispatchAsync_RegisteredHandlerWithoutWBit_DoesNotReply()
    {
        await using var transport = new FakeGemTransport(deviceId: 10);
        var router = new GemStreamRouter();
        bool invoked = false;
        router.Register(5, 1, (_, _) =>
        {
            invoked = true;
            return Task.FromResult<SecsItem?>(SecsItem.B(0x00));
        });

        var primary = HsmsMessage.CreateData(10, 5, 1, replyExpected: false, systemBytes: 2);
        await router.DispatchAsync(transport, primary);

        Assert.True(invoked);
        Assert.Empty(transport.Replies);
        Assert.Empty(transport.S9Errors);
    }

    [Fact]
    public async Task DispatchAsync_BadDeviceId_WhenValidationEnabled_SendsS9F1()
    {
        await using var transport = new FakeGemTransport(deviceId: 10);
        var router = new GemStreamRouter(expectedDeviceId: 10);
        bool invoked = false;
        router.Register(1, 1, (_, _) =>
        {
            invoked = true;
            return Task.FromResult<SecsItem?>(SecsItem.L());
        });

        var primary = HsmsMessage.CreateData(sessionId: 99, stream: 1, function: 1, replyExpected: true, systemBytes: 3);
        await router.DispatchAsync(transport, primary);

        Assert.False(invoked);
        var s9 = Assert.Single(transport.S9Errors);
        Assert.Equal((byte)1, s9.Function);
        Assert.Same(primary, s9.Offending);
    }

    [Fact]
    public async Task DispatchAsync_BadDeviceId_WhenValidationDisabled_DispatchesNormally()
    {
        await using var transport = new FakeGemTransport(deviceId: 10);
        var router = new GemStreamRouter(validateDeviceId: false);
        router.Register(1, 1, (_, _) => Task.FromResult<SecsItem?>(SecsItem.L()));

        var primary = HsmsMessage.CreateData(sessionId: 99, stream: 1, function: 1, replyExpected: true, systemBytes: 4);
        await router.DispatchAsync(transport, primary);

        Assert.Single(transport.Replies);
        Assert.Empty(transport.S9Errors);
    }

    [Fact]
    public async Task DispatchAsync_UnrecognizedStream_SendsS9F3()
    {
        await using var transport = new FakeGemTransport(deviceId: 1);
        var router = new GemStreamRouter();
        router.Register(1, 1, (_, _) => Task.FromResult<SecsItem?>(SecsItem.L()));

        var primary = HsmsMessage.CreateData(1, stream: 2, function: 13, replyExpected: true, systemBytes: 5);
        await router.DispatchAsync(transport, primary);

        var s9 = Assert.Single(transport.S9Errors);
        Assert.Equal((byte)3, s9.Function);
        Assert.Same(primary, s9.Offending);
    }

    [Fact]
    public async Task DispatchAsync_UnrecognizedFunction_SendsS9F5()
    {
        await using var transport = new FakeGemTransport(deviceId: 1);
        var router = new GemStreamRouter();
        router.Register(1, 1, (_, _) => Task.FromResult<SecsItem?>(SecsItem.L()));

        var primary = HsmsMessage.CreateData(1, stream: 1, function: 99, replyExpected: true, systemBytes: 6);
        await router.DispatchAsync(transport, primary);

        var s9 = Assert.Single(transport.S9Errors);
        Assert.Equal((byte)5, s9.Function);
        Assert.Same(primary, s9.Offending);
    }

    [Fact]
    public async Task DispatchAsync_MalformedSecs2Body_SendsS9F7WithoutCallingHandler()
    {
        await using var transport = new FakeGemTransport(deviceId: 1);
        var router = new GemStreamRouter();
        bool invoked = false;
        router.Register(1, 3, (_, _) =>
        {
            invoked = true;
            return Task.FromResult<SecsItem?>(SecsItem.L());
        });

        // Illegal format byte 0xFC with 1 length byte declaring 5 bytes (truncated)
        var malformed = HsmsMessage.CreateData(1, stream: 1, function: 3, replyExpected: true, systemBytes: 7, new byte[] { 0xFD, 0x05 });
        await router.DispatchAsync(transport, malformed);

        Assert.False(invoked);
        var s9 = Assert.Single(transport.S9Errors);
        Assert.Equal((byte)7, s9.Function);
        Assert.Same(malformed, s9.Offending);
    }

    [Fact]
    public async Task DispatchAsync_HandlerThrowsFormatException_SendsS9F7()
    {
        await using var transport = new FakeGemTransport(deviceId: 1);
        var router = new GemStreamRouter();
        router.Register(2, 41, (_, _) => throw new FormatException("Invalid RCMD structure."));

        var primary = HsmsMessage.CreateData(1, stream: 2, function: 41, replyExpected: true, systemBytes: 8, SecsItem.L());
        await router.DispatchAsync(transport, primary);

        var s9 = Assert.Single(transport.S9Errors);
        Assert.Equal((byte)7, s9.Function);
        Assert.Same(primary, s9.Offending);
        Assert.Empty(transport.Replies);
    }

    [Fact]
    public async Task DispatchAsync_HandlerTransactionTimeout_SendsS9F9()
    {
        var clock = new FakeTimeProvider();
        await using var transport = new FakeGemTransport(deviceId: 1);
        var router = new GemStreamRouter(
            validateDeviceId: false,
            transactionTimeout: TimeSpan.FromSeconds(5),
            timeProvider: clock);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        router.Register(1, 3, async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(30), clock, ct);
            return SecsItem.L();
        });

        var primary = HsmsMessage.CreateData(1, stream: 1, function: 3, replyExpected: true, systemBytes: 9, SecsItem.L());
        var dispatchTask = router.DispatchAsync(transport, primary);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        clock.Advance(TimeSpan.FromSeconds(5));
        await dispatchTask.WaitAsync(TimeSpan.FromSeconds(5));

        var s9 = Assert.Single(transport.S9Errors);
        Assert.Equal((byte)9, s9.Function);
        Assert.Same(primary, s9.Offending);
        Assert.Empty(transport.Replies);
    }

    [Fact]
    public async Task DispatchAsync_Stream9MessageWithNoHandler_DoesNotSendRecursiveS9()
    {
        await using var transport = new FakeGemTransport(deviceId: 1);
        var router = new GemStreamRouter(expectedDeviceId: 1);

        var incomingS9 = HsmsMessage.CreateS9Error(sessionId: 99, s9Function: 5, HsmsHeader.CreateData(1, 1, 1, true, 1), systemBytes: 10);
        await router.DispatchAsync(transport, incomingS9);

        Assert.Empty(transport.S9Errors);
        Assert.Empty(transport.Replies);
    }

    [Fact]
    public async Task Attach_PrimaryMessageReceived_DispatchesAndSendsReply()
    {
        await using var transport = new FakeGemTransport(deviceId: 5);
        var router = new GemStreamRouter(expectedDeviceId: 5);
        var replied = new TaskCompletionSource<SecsItem?>(TaskCreationOptions.RunContinuationsAsynchronously);

        router.Register(1, 1, (_, _) => Task.FromResult<SecsItem?>(SecsItem.L(SecsItem.A("EQ"))));
        transport.OnReplySent = (_, body) => replied.TrySetResult(body);

        using var attachment = router.Attach(transport);
        transport.RaisePrimaryMessage(HsmsMessage.CreateData(5, 1, 1, replyExpected: true, systemBytes: 11));

        var replyBody = await replied.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(replyBody);
        Assert.Equal("EQ", replyBody![0].GetString());
    }

    [Fact]
    public async Task Unregister_RemovesFunctionAndStreamCountsAccurately()
    {
        await using var transport = new FakeGemTransport(deviceId: 1);
        var router = new GemStreamRouter();
        router.Register(1, 1, _ => SecsItem.L());
        router.Register(1, 3, _ => SecsItem.L());

        Assert.True(router.Unregister(1, 3));
        Assert.False(router.Unregister(1, 3));

        await router.DispatchAsync(transport, HsmsMessage.CreateData(1, 1, 3, true, 20));
        Assert.True(router.Unregister(1, 1));
        await router.DispatchAsync(transport, HsmsMessage.CreateData(1, 1, 1, true, 21));

        var errors = transport.S9Errors.ToArray();
        Assert.Equal(2, errors.Length);
        Assert.Equal((byte)5, errors[0].Function);
        Assert.Equal((byte)3, errors[1].Function);
    }

    private sealed class FakeGemTransport : IGemTransport
    {
        public FakeGemTransport(ushort deviceId) => DeviceId = deviceId;

        public bool IsSelected => true;
        public ushort DeviceId { get; }

        public ConcurrentQueue<(HsmsMessage Primary, SecsItem? Body)> Replies { get; } = new();
        public ConcurrentQueue<(HsmsMessage Offending, byte Function)> S9Errors { get; } = new();
        public Action<HsmsMessage, SecsItem?>? OnReplySent { get; set; }

        public event EventHandler<HsmsMessage>? PrimaryMessageReceived;
        public event EventHandler<bool>? SelectedChanged;

        public void RaisePrimaryMessage(HsmsMessage message) => PrimaryMessageReceived?.Invoke(this, message);

        public Task StartAsync(CancellationToken ct = default)
        {
            SelectedChanged?.Invoke(this, true);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct = default)
        {
            SelectedChanged?.Invoke(this, false);
            return Task.CompletedTask;
        }

        public Task<HsmsMessage?> SendPrimaryAsync(
            byte stream,
            byte function,
            SecsItem? body = null,
            bool replyExpected = true,
            CancellationToken ct = default)
            => Task.FromResult<HsmsMessage?>(null);

        public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
        {
            Replies.Enqueue((primary, body));
            OnReplySent?.Invoke(primary, body);
            return Task.CompletedTask;
        }

        public Task SendS9ErrorAsync(HsmsMessage offending, byte s9Function, CancellationToken ct = default)
        {
            S9Errors.Enqueue((offending, s9Function));
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
