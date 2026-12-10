namespace Kable.Gem.Tests.G2;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Terminal;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Xunit;

public sealed class GemTerminalManagerTests
{
    [Fact]
    public void HandleS10F3_SingleDisplay_RaisesEventAndReturnsAckc10()
    {
        var manager = new GemTerminalManager();
        GemTerminalMessageEventArgs? received = null;
        manager.TerminalMessageReceived += (_, e) => received = e;

        SecsItem ack = manager.HandleS10F3(SecsItem.L(SecsItem.B(1), SecsItem.A("WAFER READY")));

        Assert.Equal(SecsItemFormat.Binary, ack.Format);
        Assert.Equal((byte)0, ack.GetBytes()[0]);
        Assert.NotNull(received);
        Assert.Equal((byte)1, received.TerminalId);
        Assert.False(received.IsMultiBlock);
        Assert.Equal(["WAFER READY"], received.Lines);
        Assert.Equal("WAFER READY", received.Text);
    }

    [Fact]
    public void HandleS10F5_MultiBlockDisplay_RaisesEventAndHonorsAckOverride()
    {
        var manager = new GemTerminalManager();
        var captured = new List<GemTerminalMessageEventArgs>();
        manager.TerminalMessageReceived += (_, e) =>
        {
            captured.Add(e);
            if (e.TerminalId == 9)
            {
                e.AcknowledgeCode = 2;
            }
        };

        SecsItem ack0 = manager.HandleS10F5(SecsItem.L(
            SecsItem.B(0),
            SecsItem.L(SecsItem.A("LINE 1"), SecsItem.A("LINE 2"))));
        Assert.Equal((byte)0, ack0.GetBytes()[0]);

        SecsItem ack2 = manager.HandleS10F5(SecsItem.L(
            SecsItem.B(9),
            SecsItem.L(SecsItem.A("NO TERMINAL"))));
        Assert.Equal((byte)2, ack2.GetBytes()[0]);

        Assert.Equal(2, captured.Count);
        Assert.True(captured[0].IsMultiBlock);
        Assert.Equal(["LINE 1", "LINE 2"], captured[0].Lines);
    }

    [Fact]
    public async Task BuildS10F1_And_SendTerminalRequestAsync_BuildAndTransmitCorrectPayload()
    {
        var manager = new GemTerminalManager();
        SecsItem body = manager.BuildS10F1(terminalId: 2, text: "OPERATOR CHECK");

        Assert.Equal(SecsItemFormat.List, body.Format);
        Assert.Equal(2, body.Count);
        Assert.Equal((byte)2, body[0].GetBytes()[0]);
        Assert.Equal("OPERATOR CHECK", body[1].GetString());

        var fakeTransport = new FakeTerminalTransport(
            HsmsMessage.CreateData(0, 10, 2, false, 1, SecsItem.B(0x01)));

        byte ack = await manager.SendTerminalRequestAsync(fakeTransport, 2, "OPERATOR CHECK");
        Assert.Equal((byte)1, ack);
        Assert.Equal((byte)10, fakeTransport.LastStream);
        Assert.Equal((byte)1, fakeTransport.LastFunction);
        Assert.True(fakeTransport.LastReplyExpected);
        Assert.NotNull(fakeTransport.LastBody);
        Assert.Equal("OPERATOR CHECK", fakeTransport.LastBody[1].GetString());
    }

    [Fact]
    public async Task HandleMessageAsync_DispatchesS10F3AndS10F5_AndThrowsFormatExceptionOnInvalidBody()
    {
        var manager = new GemTerminalManager();

        var s10f3 = HsmsMessage.CreateData(0, 10, 3, true, 10, SecsItem.L(SecsItem.B(0), SecsItem.A("HI")));
        SecsItem? s10f4 = await manager.HandleMessageAsync(s10f3);
        Assert.NotNull(s10f4);
        Assert.Equal((byte)0, s10f4.GetBytes()[0]);

        var s10f5 = HsmsMessage.CreateData(0, 10, 5, true, 11, SecsItem.L(SecsItem.B(0), SecsItem.L(SecsItem.A("A"))));
        SecsItem? s10f6 = await manager.HandleMessageAsync(s10f5);
        Assert.NotNull(s10f6);
        Assert.Equal((byte)0, s10f6.GetBytes()[0]);

        var bad = HsmsMessage.CreateData(0, 10, 3, true, 12, SecsItem.A("BAD"));
        await Assert.ThrowsAsync<FormatException>(() => manager.HandleMessageAsync(bad));
    }

    private sealed class FakeTerminalTransport(HsmsMessage? reply) : IGemTransport
    {
        public bool IsSelected => true;
        public ushort DeviceId => 0;

        public byte LastStream { get; private set; }
        public byte LastFunction { get; private set; }
        public bool LastReplyExpected { get; private set; }
        public SecsItem? LastBody { get; private set; }

#pragma warning disable CS0067
        public event EventHandler<HsmsMessage>? PrimaryMessageReceived;
        public event EventHandler<bool>? SelectedChanged;
#pragma warning restore CS0067

        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<HsmsMessage?> SendPrimaryAsync(
            byte stream,
            byte function,
            SecsItem? body = null,
            bool replyExpected = true,
            CancellationToken ct = default)
        {
            LastStream = stream;
            LastFunction = function;
            LastBody = body;
            LastReplyExpected = replyExpected;
            return Task.FromResult(reply);
        }

        public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task SendS9ErrorAsync(HsmsMessage offending, byte s9Function, CancellationToken ct = default)
            => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
