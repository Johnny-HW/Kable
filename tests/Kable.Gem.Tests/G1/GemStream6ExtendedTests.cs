namespace Kable.Gem.Tests.G1;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Data;
using Kable.Gem.Events;
using Kable.Gem.Models;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Xunit;

public sealed class GemStream6ExtendedTests
{
    private static (GemVariableRegistry Vars, GemEventManager Events, GemEventHandlers Handlers) CreateContext()
    {
        var vars = new GemVariableRegistry();
        vars.RegisterSvid(101, "Temp", SecsItem.F8(300.5), "C");
        vars.RegisterDvid(201, "LotId", SecsItemFormat.Ascii, defaultValue: SecsItem.A("DEFAULT"));
        vars.RegisterDvid(202, "Slot", SecsItemFormat.U1, defaultValue: SecsItem.U1(1));

        var events = new GemEventManager(vars);
        events.RegisterEvent(new GemEventDefinition(1000, "WaferStart", EnabledByDefault: true));
        events.RegisterEvent(new GemEventDefinition(1001, "WaferEnd", EnabledByDefault: false));
        _ = events.DefineReports([new GemReportDefinition(10, [101, 201, 202])]);
        _ = events.LinkEventReports([(1000, [10]), (1001, [10])]);

        return (vars, events, new GemEventHandlers(events));
    }

    [Theory]
    [InlineData(1000u, true)]
    [InlineData(1001u, false)]
    public async Task SendAnnotatedEventAsync_RespectsEnablementAndEncodesVidValuePairs(
        uint ceid,
        bool expectedSent)
    {
        var (_, events, _) = CreateContext();
        var transport = new RecordingTransport();
        var overrides = new Dictionary<GemId, SecsItem> { [201] = SecsItem.A("LOT-42") };

        bool sent = await events.SendAnnotatedEventAsync(ceid, transport, overrides);

        Assert.Equal(expectedSent, sent);
        if (!expectedSent)
        {
            Assert.Empty(transport.SentMessages);
            return;
        }

        var (stream, function, body) = Assert.Single(transport.SentMessages);
        Assert.Equal((byte)6, stream);
        Assert.Equal((byte)13, function);
        Assert.NotNull(body);
        Assert.Equal(ceid, body![1].GetU4());

        SecsItem rpt = body[2][0];
        Assert.Equal(10u, rpt[0].GetU4());
        Assert.Equal(3, rpt[1].Count);
        Assert.Equal(101u, rpt[1][0][0].GetU4());
        Assert.Equal(300.5, rpt[1][0][1].GetF8());
        Assert.Equal(201u, rpt[1][1][0].GetU4());
        Assert.Equal("LOT-42", rpt[1][1][1].GetString());
        Assert.Equal(202u, rpt[1][2][0].GetU4());
        Assert.Equal((byte)1, rpt[1][2][1].GetU1());
    }

    [Fact]
    public void S6F17_S6F19_S6F21_ReturnExpectedAnnotatedAndIndividualReports()
    {
        var (_, _, handlers) = CreateContext();

        // S6F17 -> S6F18
        SecsItem s6f18 = handlers.HandleS6F17(SecsItem.U4(1000));
        Assert.Equal(1000u, s6f18[1].GetU4());
        SecsItem s6f18Pairs = s6f18[2][0][1];
        Assert.Equal(101u, s6f18Pairs[0][0].GetU4());
        Assert.Equal(300.5, s6f18Pairs[0][1].GetF8());
        Assert.Equal(201u, s6f18Pairs[1][0].GetU4());
        Assert.Equal("DEFAULT", s6f18Pairs[1][1].GetString());

        // S6F19 -> S6F20
        SecsItem s6f20 = handlers.HandleS6F19(SecsItem.U4(10));
        Assert.Equal(3, s6f20.Count);
        Assert.Equal(300.5, s6f20[0].GetF8());
        Assert.Equal("DEFAULT", s6f20[1].GetString());
        Assert.Equal((byte)1, s6f20[2].GetU1());

        // S6F21 -> S6F22
        SecsItem s6f22 = handlers.HandleS6F21(SecsItem.U4(10));
        Assert.Equal(3, s6f22.Count);
        Assert.Equal(101u, s6f22[0][0].GetU4());
        Assert.Equal(300.5, s6f22[0][1].GetF8());
        Assert.Equal(201u, s6f22[1][0].GetU4());
        Assert.Equal("DEFAULT", s6f22[1][1].GetString());
        Assert.Equal(202u, s6f22[2][0].GetU4());
        Assert.Equal((byte)1, s6f22[2][1].GetU1());

        // Unknown RPTID returns empty list
        Assert.Empty(handlers.HandleS6F19(SecsItem.U4(9999)).Items);
        Assert.Empty(handlers.HandleS6F21(SecsItem.U4(9999)).Items);

        // Malformed bodies throw FormatException
        Assert.Throws<FormatException>(() => handlers.HandleS6F17(null));
        Assert.Throws<FormatException>(() => handlers.HandleS6F19(SecsItem.L()));
        Assert.Throws<FormatException>(() => handlers.HandleS6F21(SecsItem.F8(1.0)));
    }

    private sealed class RecordingTransport : IGemTransport
    {
        public List<(byte Stream, byte Function, SecsItem? Body)> SentMessages { get; } = [];
        public bool IsConnected => true;
        public bool IsSelected => true;
        public ushort DeviceId => 1;

        public event EventHandler<bool>? SelectedChanged
        {
            add { }
            remove { }
        }

        public event EventHandler<HsmsMessage>? PrimaryMessageReceived
        {
            add { }
            remove { }
        }

        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<HsmsMessage?> SendPrimaryAsync(
            byte stream,
            byte function,
            SecsItem? body = null,
            bool replyExpected = true,
            CancellationToken ct = default)
        {
            SentMessages.Add((stream, function, body));
            return Task.FromResult<HsmsMessage?>(null);
        }

        public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task SendS9ErrorAsync(HsmsMessage offendingMessage, byte s9Function, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
