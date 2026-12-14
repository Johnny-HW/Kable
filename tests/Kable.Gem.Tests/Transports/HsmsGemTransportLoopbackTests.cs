namespace Kable.Gem.Tests.Transports;

using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Kable.Gem.Routing;
using Kable.Gem.Transports;
using Kable.Hsms;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class HsmsGemTransportLoopbackTests
{
    [Fact]
    public async Task HsmsServerGemTransport_PassiveEquipment_WiresSelectionRoutingAndS9OverLoopback()
    {
        var serverOptions = new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = 10,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10)
        };

        await using var transport = new HsmsServerGemTransport(serverOptions);
        var selectedEvents = new ConcurrentQueue<bool>();
        var selectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deselectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        transport.SelectedChanged += (_, selected) =>
        {
            selectedEvents.Enqueue(selected);
            if (selected)
            {
                selectedTcs.TrySetResult(true);
            }
            else
            {
                deselectedTcs.TrySetResult(false);
            }
        };

        var router = new GemStreamRouter(expectedDeviceId: 10);
        router.Register(1, 1, (_, _) => Task.FromResult<SecsItem?>(SecsItem.L(SecsItem.A("KABLE"), SecsItem.A("3.0"))));
        using var attachment = router.Attach(transport);

        await transport.StartAsync();
        transport.DeviceId.ShouldBe((ushort)10);
        transport.IsSelected.ShouldBeFalse();

        await using var hostClient = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = transport.Server.Port,
            SessionId = 10,
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });

        var hostReceived = new ConcurrentQueue<HsmsMessage>();
        var s9Received = new TaskCompletionSource<HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        hostClient.PrimaryMessageReceived += (_, msg) =>
        {
            hostReceived.Enqueue(msg);
            if (msg.Header.Stream == 6 && msg.Header.Function == 11)
            {
                _ = hostClient.ReplyAsync(msg, SecsItem.B(0x00));
            }
            else if (msg.Header.Stream == 9)
            {
                s9Received.TrySetResult(msg);
            }
        };

        await hostClient.ConnectAsync();
        (await selectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5))).ShouldBeTrue();
        transport.IsSelected.ShouldBeTrue();

        // Host -> Equipment S1F1 -> S1F2
        var s1f2 = await hostClient.SendPrimaryAsync(1, 1);
        s1f2.ShouldNotBeNull();
        s1f2!.Header.Function.ShouldBe((byte)2);
        s1f2.DecodeBody()![0].GetString().ShouldBe("KABLE");

        // Equipment -> Host S6F11 -> S6F12
        var s6f12 = await transport.SendPrimaryAsync(6, 11, SecsItem.L(SecsItem.U4(1), SecsItem.U4(100), SecsItem.L()));
        s6f12.ShouldNotBeNull();
        s6f12!.Header.Function.ShouldBe((byte)12);
        s6f12.DecodeBody()!.GetBytes()[0].ShouldBe((byte)0x00);

        // Host -> Equipment unrecognized S2F99 -> S9F3
        await hostClient.SendPrimaryAsync(2, 99, replyExpected: false);
        var s9f3 = await s9Received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        s9f3.Header.Stream.ShouldBe((byte)9);
        s9f3.Header.Function.ShouldBe((byte)3);
        s9f3.DecodeBody()!.GetBytes().Length.ShouldBe(HsmsHeader.HeaderSize);

        // Disconnect -> SelectedChanged(false)
        await hostClient.DisconnectAsync();
        (await deselectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5))).ShouldBeFalse();
        transport.IsSelected.ShouldBeFalse();
        selectedEvents.ToArray().ShouldBe([true, false]);
    }

    [Fact]
    public async Task HsmsClientGemTransport_ActiveEquipment_WiresSelectionRoutingAndS9OverLoopback()
    {
        await using var hostServer = new HsmsServer(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = 20,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10)
        });

        var hostSelectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hostS9Tcs = new TaskCompletionSource<HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        hostServer.SessionSelected += (_, _) => hostSelectedTcs.TrySetResult(true);
        hostServer.PrimaryMessageReceived += (_, args) =>
        {
            var msg = args.Message;
            if (msg.Header.Stream == 6 && msg.Header.Function == 11)
            {
                _ = hostServer.ReplyAsync(msg, SecsItem.B(0x00));
            }
            else if (msg.Header.Stream == 9)
            {
                hostS9Tcs.TrySetResult(msg);
            }
        };

        await hostServer.StartAsync();

        var clientOptions = new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = hostServer.Port,
            SessionId = 20,
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        };

        await using var transport = new HsmsClientGemTransport(clientOptions);
        var selectedEvents = new ConcurrentQueue<bool>();
        transport.SelectedChanged += (_, selected) => selectedEvents.Enqueue(selected);

        var router = new GemStreamRouter(expectedDeviceId: 20);
        router.Register(1, 1, (_, _) => Task.FromResult<SecsItem?>(SecsItem.L(SecsItem.A("ACTIVE_EQ"), SecsItem.A("1.2"))));
        using var attachment = router.Attach(transport);

        await transport.StartAsync();
        await hostSelectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        transport.IsSelected.ShouldBeTrue();
        transport.DeviceId.ShouldBe((ushort)20);

        // Host -> Active Equipment S1F1 -> S1F2
        var s1f2 = await hostServer.SendPrimaryAsync(1, 1);
        s1f2.ShouldNotBeNull();
        s1f2!.DecodeBody()![0].GetString().ShouldBe("ACTIVE_EQ");

        // Active Equipment -> Host S6F11 -> S6F12
        var s6f12 = await transport.SendPrimaryAsync(6, 11, SecsItem.L(SecsItem.U4(2), SecsItem.U4(200), SecsItem.L()));
        s6f12.ShouldNotBeNull();
        s6f12!.DecodeBody()!.GetBytes()[0].ShouldBe((byte)0x00);

        // Host -> Active Equipment unrecognized function S1F99 -> S9F5
        await hostServer.SendPrimaryAsync(1, 99, replyExpected: false);
        var s9f5 = await hostS9Tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        s9f5.Header.Stream.ShouldBe((byte)9);
        s9f5.Header.Function.ShouldBe((byte)5);

        await transport.StopAsync();
        transport.IsSelected.ShouldBeFalse();
        selectedEvents.ToArray().ShouldBe([true, false]);
    }

    [Fact]
    public async Task HsmsClientGemTransport_InterfaceDouble_SendsS9ErrorAsS9FxPrimary()
    {
        var fakeClient = new StubHsmsClient(sessionId: 7);
        await using var transport = new HsmsClientGemTransport(fakeClient);
        var selectedChanges = new ConcurrentQueue<bool>();
        transport.SelectedChanged += (_, s) => selectedChanges.Enqueue(s);

        await transport.StartAsync();
        transport.IsSelected.ShouldBeTrue();
        transport.DeviceId.ShouldBe((ushort)7);

        var offending = HsmsMessage.CreateData(7, 2, 99, replyExpected: true, systemBytes: 42);
        await transport.SendS9ErrorAsync(offending, 5);

        var sent = fakeClient.SentPrimaries.ShouldHaveSingleItem();
        sent.Stream.ShouldBe((byte)9);
        sent.Function.ShouldBe((byte)5);
        sent.ReplyExpected.ShouldBeFalse();
        sent.Body!.GetBytes().Length.ShouldBe(HsmsHeader.HeaderSize);

        await transport.StopAsync();
        transport.IsSelected.ShouldBeFalse();
        selectedChanges.ToArray().ShouldBe([true, false]);
    }

    private sealed class StubHsmsClient : IHsmsClient
    {
        public StubHsmsClient(ushort sessionId) => SessionId = sessionId;

        public bool IsConnected { get; private set; }
        public bool IsSelected { get; private set; }
        public ushort SessionId { get; }
        public ConcurrentQueue<(byte Stream, byte Function, SecsItem? Body, bool ReplyExpected)> SentPrimaries { get; } = new();

        public event EventHandler<HsmsMessage>? PrimaryMessageReceived;

        public Task ConnectAsync(System.Threading.CancellationToken ct = default)
        {
            IsConnected = true;
            IsSelected = true;
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(System.Threading.CancellationToken ct = default)
        {
            IsSelected = false;
            IsConnected = false;
            return Task.CompletedTask;
        }

        public Task<HsmsMessage?> SendPrimaryAsync(
            byte stream,
            byte function,
            SecsItem? body = null,
            bool replyExpected = true,
            System.Threading.CancellationToken ct = default)
        {
            SentPrimaries.Enqueue((stream, function, body, replyExpected));
            return Task.FromResult<HsmsMessage?>(null);
        }

        public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, System.Threading.CancellationToken ct = default)
            => Task.CompletedTask;

        public Task LinktestAsync(System.Threading.CancellationToken ct = default)
            => Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            _ = PrimaryMessageReceived;
            return ValueTask.CompletedTask;
        }
    }
}
