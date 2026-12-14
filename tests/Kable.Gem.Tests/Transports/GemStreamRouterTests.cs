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
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemStreamRouterTests
{
    [Theory]
    [InlineData((byte)1, (byte)1, true)]
    [InlineData((byte)5, (byte)1, false)]
    public async Task DispatchAsync_RegisteredHandler_RespectsWBit(byte stream, byte function, bool replyExpected)
    {
        await using var transport = new FakeGemTransport(deviceId: 10);
        var router = new GemStreamRouter();
        bool invoked = false;
        router.Register(stream, function, (_, _) =>
        {
            invoked = true;
            return Task.FromResult<SecsItem?>(replyExpected
                ? SecsItem.L(SecsItem.A("MODEL"), SecsItem.A("1.0"))
                : SecsItem.B(0x00));
        });

        var primary = HsmsMessage.CreateData(10, stream, function, replyExpected: replyExpected, systemBytes: 1);
        await router.DispatchAsync(transport, primary);

        invoked.ShouldBeTrue();
        transport.S9Errors.ShouldBeEmpty();
        if (replyExpected)
        {
            var reply = transport.Replies.ShouldHaveSingleItem();
            reply.Primary.ShouldBeSameAs(primary);
            reply.Body.ShouldNotBeNull();
            reply.Body![0].GetString().ShouldBe("MODEL");
        }
        else
        {
            transport.Replies.ShouldBeEmpty();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DispatchAsync_BadDeviceId_RespectsValidationSetting(bool validateDeviceId)
    {
        await using var transport = new FakeGemTransport(deviceId: 10);
        var router = validateDeviceId
            ? new GemStreamRouter(expectedDeviceId: 10)
            : new GemStreamRouter(validateDeviceId: false);
        bool invoked = false;
        router.Register(1, 1, (_, _) =>
        {
            invoked = true;
            return Task.FromResult<SecsItem?>(SecsItem.L());
        });

        var primary = HsmsMessage.CreateData(sessionId: 99, stream: 1, function: 1, replyExpected: true, systemBytes: 3);
        await router.DispatchAsync(transport, primary);

        if (validateDeviceId)
        {
            invoked.ShouldBeFalse();
            var s9 = transport.S9Errors.ShouldHaveSingleItem();
            s9.Function.ShouldBe((byte)1);
            s9.Offending.ShouldBeSameAs(primary);
            transport.Replies.ShouldBeEmpty();
        }
        else
        {
            invoked.ShouldBeTrue();
            transport.Replies.ShouldHaveSingleItem();
            transport.S9Errors.ShouldBeEmpty();
        }
    }

    [Theory]
    [InlineData((byte)2, (byte)13, false, false, (byte)3)]
    [InlineData((byte)1, (byte)99, false, false, (byte)5)]
    [InlineData((byte)1, (byte)3, true, false, (byte)7)]
    [InlineData((byte)2, (byte)41, false, true, (byte)7)]
    public async Task DispatchAsync_InvalidMessageOrHandlerFault_SendsExpectedS9Error(
        byte stream,
        byte function,
        bool malformedBody,
        bool handlerThrowsFormat,
        byte expectedS9Function)
    {
        await using var transport = new FakeGemTransport(deviceId: 1);
        var router = new GemStreamRouter();
        bool invoked = false;

        if (handlerThrowsFormat)
        {
            router.Register(stream, function, (_, _) => throw new FormatException("Invalid RCMD structure."));
        }
        else if (malformedBody)
        {
            router.Register(stream, function, (_, _) =>
            {
                invoked = true;
                return Task.FromResult<SecsItem?>(SecsItem.L());
            });
        }
        else
        {
            router.Register(1, 1, (_, _) => Task.FromResult<SecsItem?>(SecsItem.L()));
        }

        // Illegal format byte 0xFD with 1 length byte declaring 5 bytes (truncated) when malformedBody is true
        var primary = malformedBody
            ? HsmsMessage.CreateData(1, stream, function, replyExpected: true, systemBytes: 7, new byte[] { 0xFD, 0x05 })
            : HsmsMessage.CreateData(1, stream, function, replyExpected: true, systemBytes: 8, SecsItem.L());

        await router.DispatchAsync(transport, primary);

        if (malformedBody)
        {
            invoked.ShouldBeFalse();
        }

        var s9 = transport.S9Errors.ShouldHaveSingleItem();
        s9.Function.ShouldBe(expectedS9Function);
        s9.Offending.ShouldBeSameAs(primary);
        transport.Replies.ShouldBeEmpty();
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
            var waitUntilCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = ct.Register(() => waitUntilCancelled.TrySetCanceled(ct));
            await waitUntilCancelled.Task;
            return SecsItem.L();
        });

        var primary = HsmsMessage.CreateData(1, stream: 1, function: 3, replyExpected: true, systemBytes: 9, SecsItem.L());
        var dispatchTask = router.DispatchAsync(transport, primary);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        clock.Advance(TimeSpan.FromSeconds(5));
        await dispatchTask.WaitAsync(TimeSpan.FromSeconds(5));

        var s9 = transport.S9Errors.ShouldHaveSingleItem();
        s9.Function.ShouldBe((byte)9);
        s9.Offending.ShouldBeSameAs(primary);
        transport.Replies.ShouldBeEmpty();
    }

    [Fact]
    public async Task DispatchAsync_Stream9MessageWithNoHandler_DoesNotSendRecursiveS9()
    {
        await using var transport = new FakeGemTransport(deviceId: 1);
        var router = new GemStreamRouter(expectedDeviceId: 1);

        var incomingS9 = HsmsMessage.CreateS9Error(sessionId: 99, s9Function: 5, HsmsHeader.CreateData(1, 1, 1, true, 1), systemBytes: 10);
        await router.DispatchAsync(transport, incomingS9);

        transport.S9Errors.ShouldBeEmpty();
        transport.Replies.ShouldBeEmpty();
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
        replyBody.ShouldNotBeNull();
        replyBody![0].GetString().ShouldBe("EQ");
    }

    [Fact]
    public async Task Unregister_RemovesFunctionAndStreamCountsAccurately()
    {
        await using var transport = new FakeGemTransport(deviceId: 1);
        var router = new GemStreamRouter();
        router.Register(1, 1, _ => SecsItem.L());
        router.Register(1, 3, _ => SecsItem.L());

        (router.Unregister(1, 3)).ShouldBeTrue();
        (router.Unregister(1, 3)).ShouldBeFalse();

        await router.DispatchAsync(transport, HsmsMessage.CreateData(1, 1, 3, true, 20));
        (router.Unregister(1, 1)).ShouldBeTrue();
        await router.DispatchAsync(transport, HsmsMessage.CreateData(1, 1, 1, true, 21));

        var errors = transport.S9Errors.ToArray();
        errors.Length.ShouldBe(2);
        errors[0].Function.ShouldBe((byte)5);
        errors[1].Function.ShouldBe((byte)3);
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
