namespace Kable.Gem.Tests.G1;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Alarms;
using Kable.Gem.Data;
using Kable.Gem.Dialects;
using Kable.Gem.Events;
using Kable.Gem.Host;
using Kable.Gem.Limits;
using Kable.Gem.Models;
using Kable.Gem.States;
using Kable.Gem.Tests.Acceptance;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class GemDialectIntegrationTests
{
    [Fact]
    public void ClockFormat12And16_HonorsDialectOptionInClockService()
    {
        var tp = new FakeTimeProvider(new DateTimeOffset(2026, 3, 9, 7, 5, 4, 370, TimeSpan.Zero));
        GemOptions fab200 = GemFabProfiles.Fab200mm();
        fab200.TimeProvider = tp;

        var clock12 = new GemClockService(fab200);
        Assert.Equal(GemClockFormat.Format12, clock12.ClockFormat);
        Assert.Equal("260309070504", clock12.HandleS2F17().GetString());

        GemOptions fab300 = GemFabProfiles.Fab300mm();
        fab300.TimeProvider = tp;

        var clock16 = new GemClockService(fab300);
        Assert.Equal(GemClockFormat.Format16, clock16.ClockFormat);
        Assert.Equal("2026030907050437", clock16.HandleS2F17().GetString());
    }

    [Fact]
    public void ReportDefinitionPolicy_OverwriteVsMerge_AppliesToS2F33AndS2F35()
    {
        var vars = new GemVariableRegistry();
        vars.RegisterSvid(101, "V1", SecsItem.U4(1));
        vars.RegisterSvid(102, "V2", SecsItem.U4(2));
        vars.RegisterSvid(103, "V3", SecsItem.U4(3));

        var overwriteEvents = new GemEventManager(vars, new GemDialectOptions { ReportDefinitionPolicy = GemReportDefinitionPolicy.Overwrite });
        overwriteEvents.RegisterEvent(new GemEventDefinition("CEID_LOT_START", "LotStart"));
        Assert.Equal((byte)0, overwriteEvents.DefineReports([new GemReportDefinition("RPT_LOT", [101, 102])]));
        Assert.Equal((byte)0, overwriteEvents.DefineReports([new GemReportDefinition("RPT_LOT", [103])]));
        Assert.Equal<GemId>([103u], overwriteEvents.GetReportVariableIds("RPT_LOT"));

        Assert.Equal((byte)0, overwriteEvents.DefineReports([new GemReportDefinition(20, [101])]));
        Assert.Equal((byte)0, overwriteEvents.LinkEventReports([("CEID_LOT_START", ["RPT_LOT"])]));
        Assert.Equal((byte)0, overwriteEvents.LinkEventReports([("CEID_LOT_START", [20u])]));
        Assert.Equal<GemId>([20u], overwriteEvents.GetLinkedReportIds("CEID_LOT_START"));

        var mergeEvents = new GemEventManager(vars, new GemDialectOptions { ReportDefinitionPolicy = GemReportDefinitionPolicy.Merge });
        mergeEvents.RegisterEvent(new GemEventDefinition("CEID_LOT_START", "LotStart"));
        Assert.Equal((byte)0, mergeEvents.DefineReports([new GemReportDefinition("RPT_LOT", [101, 102])]));
        Assert.Equal((byte)0, mergeEvents.DefineReports([new GemReportDefinition("RPT_LOT", [102, 103])]));
        Assert.Equal<GemId>([101u, 102u, 103u], mergeEvents.GetReportVariableIds("RPT_LOT"));

        Assert.Equal((byte)0, mergeEvents.DefineReports([new GemReportDefinition(20, [101])]));
        Assert.Equal((byte)0, mergeEvents.LinkEventReports([("CEID_LOT_START", ["RPT_LOT"])]));
        Assert.Equal((byte)0, mergeEvents.LinkEventReports([("CEID_LOT_START", ["RPT_LOT", 20u])]));
        Assert.Equal<GemId>(["RPT_LOT", 20u], mergeEvents.GetLinkedReportIds("CEID_LOT_START"));
    }

    [Fact]
    public async Task S6F11RequireReply_TogglesWBitAndSymbolicAsciiIdsEncodeAsAscii()
    {
        var vars = new GemVariableRegistry(new GemOptions { RegisterDevelopmentDefaults = false });
        vars.RegisterSvid("SVID_LOT_ID", "LotId", SecsItem.A("LOT-77"));
        Assert.False(vars.TryGetDefinition(GemVariableRegistry.ClockSvid, out _));

        var transport = new CapturingGemTransport();
        var noReplyEvents = new GemEventManager(vars, new GemDialectOptions { S6F11RequireReply = false });
        noReplyEvents.RegisterEvent(new GemEventDefinition("CEID_LOT_START", "LotStart"));
        noReplyEvents.DefineReports([new GemReportDefinition("RPT_LOT", ["SVID_LOT_ID"])]);
        noReplyEvents.LinkEventReports([("CEID_LOT_START", ["RPT_LOT"])]);

        Assert.True(await noReplyEvents.TriggerEventAsync("CEID_LOT_START", transport));
        var sentNoReply = Assert.Single(transport.Sent);
        Assert.False(sentNoReply.ReplyExpected);
        Assert.Equal(SecsItemFormat.Ascii, sentNoReply.Body![1].Format);
        Assert.Equal("CEID_LOT_START", sentNoReply.Body[1].GetString());
        Assert.Equal("RPT_LOT", sentNoReply.Body[2][0][0].GetString());
        Assert.Equal("LOT-77", sentNoReply.Body[2][0][1][0].GetString());

        var withReplyEvents = new GemEventManager(vars, new GemDialectOptions { S6F11RequireReply = true });
        withReplyEvents.RegisterEvent(new GemEventDefinition("CEID_LOT_START", "LotStart"));
        Assert.True(await withReplyEvents.TriggerEventAsync("CEID_LOT_START", transport));
        Assert.True(transport.Sent[1].ReplyExpected);
    }

    [Fact]
    public void U2AndAsciiIdFormats_EncodeWirePayloadsAcrossManagers()
    {
        var u2Options = GemFabProfiles.Fab200mm();
        var vars = new GemVariableRegistry(u2Options);
        vars.RegisterSvid(100, "Temp", SecsItem.F8(22.5), "C");
        var varHandlers = new GemVariableHandlers(vars);

        SecsItem s1f12 = varHandlers.HandleS1F11(SecsItem.L(SecsItem.U2(100)));
        Assert.Equal(SecsItemFormat.U2, s1f12[0][0].Format);
        Assert.Equal((ushort)100, s1f12[0][0].GetU2());

        var alarms = new GemAlarmManager(u2Options.Dialect);
        alarms.RegisterAlarm(new GemAlarmDefinition(55, "DoorOpen", Code: 1));
        SecsItem s5f1 = alarms.BuildS5F1Body(55, isSet: true);
        Assert.Equal(SecsItemFormat.U2, s5f1[1].Format);
        Assert.Equal((ushort)55, s5f1[1].GetU2());

        var limits = new GemLimitsManager(dialect: new GemDialectOptions { IdFormat = GemIdFormat.Ascii });
        limits.DefineLimit(new GemLimitDefinition("VID_PRESSURE", 1, SecsItem.F8(10.0), SecsItem.F8(1.0)));
        SecsItem s2f48 = limits.HandleS2F47(SecsItem.L(SecsItem.A("VID_PRESSURE")));
        Assert.Equal(SecsItemFormat.Ascii, s2f48[0][0].Format);
        Assert.Equal("VID_PRESSURE", s2f48[0][0].GetString());
    }

    [Fact]
    public async Task GemEngine_HonorsRegisterDefaultsFalse_AutoInitiateFalse_AndStrictDeviceId()
    {
        var options = new GemOptions
        {
            DeviceId = 1,
            RegisterDevelopmentDefaults = false,
            Dialect = new GemDialectOptions
            {
                AutoInitiateS1F13 = false,
                StrictDeviceIdValidation = true,
                S6F11RequireReply = false
            }
        };

        await using var pair = await GemAcceptancePair.CreateAsync(
            options,
            sessionId: 1,
            connectHost: true,
            waitCommunicating: false);

        Assert.Same(options, pair.Engine.Options);
        Assert.Empty(pair.Engine.Variables.GetDefinitions());
        Assert.Equal(0, pair.Engine.Roles.Count);
        Assert.True(pair.Engine.Router.ValidateDeviceId);

        // Give transport a brief moment; equipment must NOT auto-initiate S1F13
        await Task.Delay(50);
        Assert.False(pair.Engine.State.IsCommunicating);

        // Host initiates S1F13 -> Communicating
        GemEstablishCommResult est = await pair.Host.EstablishCommAsync();
        Assert.True(est.Accepted);
        Assert.True(pair.Engine.State.IsCommunicating);

        // Custom symbolic role binding + ASCII CEID trigger with S6F11RequireReply = false
        pair.Engine.Roles.Bind(GemSemanticRoles.E87.CarrierArrived, "CEID_CARRIER_ARRIVED");
        pair.Engine.Events.RegisterEvent(new GemEventDefinition("CEID_CARRIER_ARRIVED", "CarrierArrived"));
        var eventTcs = new TaskCompletionSource<GemHostEventReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Host.EventReportReceived += (_, e) => eventTcs.TrySetResult(e);

        Assert.True(await pair.Engine.TriggerEventAsync("CEID_CARRIER_ARRIVED"));
        GemHostEventReport report = await eventTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new GemId("CEID_CARRIER_ARRIVED"), report.Ceid);
        Assert.False(report.RawMessage.Header.WBit);

        // StrictDeviceIdValidation sends S9F1 on mismatched SessionId over the wire
        await using var rogueHost = new GemHostSimulator(new Kable.Hsms.HsmsOptions
        {
            Host = "127.0.0.1",
            Port = pair.Transport.Server.Port,
            SessionId = 99,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T5ConnectSeparation = TimeSpan.Zero
        });
        var s9Tcs = new TaskCompletionSource<GemHostS9Error>(TaskCreationOptions.RunContinuationsAsynchronously);
        rogueHost.S9ErrorReceived += (_, err) => s9Tcs.TrySetResult(err);
        await rogueHost.ConnectAsync();
        await rogueHost.SendRawAsync(1, 1, replyExpected: false);
        GemHostS9Error s9 = await s9Tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((byte)1, s9.Function);
    }

    [Fact]
    public async Task Fab200mmVsFab300mm_TogglesOptionalHandlersAndWireFormats()
    {
        GemOptions fab200 = GemFabProfiles.Fab200mm();
        fab200.DeviceId = 1;
        await using var eq200 = await GemAcceptancePair.CreateAsync(fab200, sessionId: 1);
        var s9Tcs = new TaskCompletionSource<GemHostS9Error>(TaskCreationOptions.RunContinuationsAsynchronously);
        eq200.Host.S9ErrorReceived += (_, err) => s9Tcs.TrySetResult(err);
        await eq200.Host.SendRawAsync(2, 49, SecsItem.L(), replyExpected: false);
        GemHostS9Error s9 = await s9Tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((byte)5, s9.Function);

        GemOptions fab300 = GemFabProfiles.Fab300mm();
        fab300.DeviceId = 2;
        await using var eq300 = await GemAcceptancePair.CreateAsync(fab300, sessionId: 2);
        eq300.Engine.Commands.RegisterHandler("GO", (_, _) => Task.FromResult(new GemRemoteCommandResult(GemHcack.Acknowledge)));
        HsmsMessage? s2f50 = await eq300.Host.SendRawAsync(2, 49, SecsItem.L(
            SecsItem.U4(1),
            SecsItem.A("C1"),
            SecsItem.A("GO"),
            SecsItem.L()));
        Assert.Equal((byte)0, s2f50!.DecodeBody()![0].GetBytes()[0]);
    }

    private sealed class CapturingGemTransport : IGemTransport
    {
        public bool IsSelected => true;
        public ushort DeviceId => 1;
        public List<(byte Stream, byte Function, SecsItem? Body, bool ReplyExpected)> Sent { get; } = [];

        public event EventHandler<HsmsMessage>? PrimaryMessageReceived { add { } remove { } }
        public event EventHandler<bool>? SelectedChanged { add { } remove { } }

        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<HsmsMessage?> SendPrimaryAsync(
            byte stream,
            byte function,
            SecsItem? body = null,
            bool replyExpected = true,
            CancellationToken ct = default)
        {
            Sent.Add((stream, function, body, replyExpected));
            return Task.FromResult<HsmsMessage?>(null);
        }

        public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task SendS9ErrorAsync(HsmsMessage offending, byte s9Function, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
