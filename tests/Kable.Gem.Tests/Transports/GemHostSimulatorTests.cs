namespace Kable.Gem.Tests.Transports;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Kable.Gem.Host;
using Kable.Gem.Models;
using Kable.Gem.Routing;
using Kable.Gem.Transports;
using Kable.Hsms;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Xunit;

public sealed class GemHostSimulatorTests
{
    [Fact]
    public async Task GemHostSimulator_AllPrimaryHelpers_RoundTripAgainstEquipmentRouter()
    {
        var serverOptions = new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = 1,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10)
        };

        await using var equipment = new HsmsServerGemTransport(serverOptions);
        var router = new GemStreamRouter(expectedDeviceId: 1);
        RegisterEquipmentStubs(router);
        using var attachment = router.Attach(equipment);

        var selectedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        equipment.SelectedChanged += (_, selected) =>
        {
            if (selected)
            {
                selectedTcs.TrySetResult();
            }
        };

        await equipment.StartAsync();

        await using var host = new GemHostSimulator(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = equipment.Server.Port,
            SessionId = 1,
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });

        await host.ConnectAsync();
        await selectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(host.IsConnected);
        Assert.True(host.IsSelected);

        var s1f14 = await host.EstablishCommAsync();
        Assert.True(s1f14.Accepted);
        Assert.Equal("EQ-1", s1f14.ModelName);
        Assert.Equal("3.0.2", s1f14.SoftwareRevision);

        var s1f2 = await host.AreYouThereAsync();
        Assert.Equal("EQ-1", s1f2.ModelName);
        Assert.Equal("3.0.2", s1f2.SoftwareRevision);

        Assert.Equal((byte)0, await host.RequestOfflineAsync());
        Assert.Equal((byte)0, await host.RequestOnlineAsync());

        var svs = await host.RequestStatusVariablesAsync([100, 101]);
        Assert.Equal(2, svs.Count);
        Assert.Equal(42u, svs[0].GetU4());
        Assert.Equal("READY", svs[1].GetString());

        var namelist = await host.RequestSvNamelistAsync([100]);
        var svInfo = Assert.Single(namelist);
        Assert.Equal(new GemId(100u), svInfo.Id);
        Assert.Equal("ChamberTemp", svInfo.Name);
        Assert.Equal("C", svInfo.Units);

        var ecs = await host.RequestEcAsync([200]);
        Assert.Equal(15.5, Assert.Single(ecs).GetF8());

        Assert.Equal((byte)0, await host.SendEcAsync(new Dictionary<GemId, SecsItem> { [200] = SecsItem.F8(22.5) }));
        Assert.Equal((byte)0, await host.DefineReportAsync(1, [new GemReportDefinition(10, [100, 101])]));
        Assert.Equal((byte)0, await host.LinkEventReportAsync(2, new Dictionary<GemId, IReadOnlyList<GemId>> { [1000] = [10] }));
        Assert.Equal((byte)0, await host.EnableEventsAsync(true, [1000]));

        var rcmd = await host.SendRemoteCommandAsync("START", new Dictionary<string, SecsItem> { ["LOT"] = SecsItem.A("L01") });
        Assert.Equal(GemHcack.Acknowledge, rcmd.Hcack);

        var spoolCfg = await host.ConfigureSpoolingAsync([(6, [11]), (5, [1])]);
        Assert.True(spoolCfg.Accepted);

        Assert.Equal((byte)0, await host.EnableAlarmsAsync(true, 500));
        Assert.Equal((byte)0, await host.PurgeOrTransmitSpoolAsync(0));
        Assert.Equal((byte)0, await host.DownloadRecipeAsync("PP01", new byte[] { 1, 2, 3, 4 }));

        var uploaded = await host.UploadRecipeAsync("PP01");
        Assert.NotNull(uploaded);
        Assert.Equal("PP01", uploaded!.Ppid);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, uploaded.Body.ToArray());

        Assert.Equal((byte)0, await host.SendTerminalDisplayAsync(0, "HELLO"));
    }

    [Fact]
    public async Task GemHostSimulator_AutonomousInboundEvents_RaiseTypedEventsAndAutoReply()
    {
        await using var equipment = new HsmsServerGemTransport(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = 2,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10)
        });

        var selectedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        equipment.SelectedChanged += (_, selected) =>
        {
            if (selected)
            {
                selectedTcs.TrySetResult();
            }
        };

        await equipment.StartAsync();

        await using var host = new GemHostSimulator(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = equipment.Server.Port,
            SessionId = 2,
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });

        var establishTcs = new TaskCompletionSource<GemHostEstablishCommEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var eventTcs = new TaskCompletionSource<GemHostEventReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var alarmTcs = new TaskCompletionSource<GemHostAlarmReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var terminalTcs = new TaskCompletionSource<GemHostTerminalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var s9Tcs = new TaskCompletionSource<GemHostS9Error>(TaskCreationOptions.RunContinuationsAsynchronously);

        host.EstablishCommReceived += (_, e) => establishTcs.TrySetResult(e);
        host.EventReportReceived += (_, e) => eventTcs.TrySetResult(e);
        host.AlarmReportReceived += (_, e) => alarmTcs.TrySetResult(e);
        host.TerminalRequestReceived += (_, e) => terminalTcs.TrySetResult(e);
        host.S9ErrorReceived += (_, e) => s9Tcs.TrySetResult(e);

        await host.ConnectAsync();
        await selectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Equipment -> Host S1F13
        var s1f14 = await equipment.SendPrimaryAsync(1, 13, SecsItem.L(SecsItem.A("EQ-2"), SecsItem.A("1.0")));
        Assert.NotNull(s1f14);
        Assert.Equal((byte)0x00, s1f14!.DecodeBody()![0].GetBytes()[0]);
        var est = await establishTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("EQ-2", est.ModelName);
        Assert.Equal("1.0", est.SoftwareRevision);

        // Equipment -> Host S6F11
        var s6f12 = await equipment.SendPrimaryAsync(
            6,
            11,
            SecsItem.L(
                SecsItem.U4(7),
                SecsItem.U4(1000),
                SecsItem.L(SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(99))))));
        Assert.NotNull(s6f12);
        Assert.Equal((byte)0x00, s6f12!.DecodeBody()!.GetBytes()[0]);
        var ev = await eventTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(7u, ev.DataId);
        Assert.Equal(new GemId(1000u), ev.Ceid);
        Assert.Single(ev.Reports);
        Assert.Equal(new GemId(10u), ev.Reports[0].Rptid);
        Assert.Equal(99u, ev.Reports[0].Values[0].GetU4());

        // Equipment -> Host S5F1
        var s5f2 = await equipment.SendPrimaryAsync(
            5,
            1,
            SecsItem.L(SecsItem.B(0x81), SecsItem.U4(500), SecsItem.A("OVERTEMP")));
        Assert.NotNull(s5f2);
        Assert.Equal((byte)0x00, s5f2!.DecodeBody()!.GetBytes()[0]);
        var alarm = await alarmTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(alarm.IsSet);
        Assert.Equal(new GemId(500u), alarm.AlarmId);
        Assert.Equal("OVERTEMP", alarm.Text);

        // Equipment -> Host S10F1
        var s10f2 = await equipment.SendPrimaryAsync(
            10,
            1,
            SecsItem.L(SecsItem.B(0x01), SecsItem.A("OPERATOR CHECK")));
        Assert.NotNull(s10f2);
        Assert.Equal((byte)0x00, s10f2!.DecodeBody()!.GetBytes()[0]);
        var term = await terminalTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((byte)1, term.TerminalId);
        Assert.Equal("OPERATOR CHECK", term.Text);

        // Host -> Equipment S1F99 -> Equipment Router sends S9F5 -> Host S9ErrorReceived
        var router = new GemStreamRouter(expectedDeviceId: 2);
        router.Register(1, 1, _ => SecsItem.L());
        using var routerAttachment = router.Attach(equipment);

        await host.SendRawAsync(1, 99, replyExpected: false);
        var s9 = await s9Tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((byte)5, s9.Function);
        Assert.NotNull(s9.OffendingHeader);
        Assert.Equal((byte)1, s9.OffendingHeader!.Value.Stream);
        Assert.Equal((byte)99, s9.OffendingHeader!.Value.Function);
    }

    [Fact]
    public async Task GemHostSimulator_RejectedCommandSpoolAndMissingRecipe_DecodesDetails()
    {
        await using var equipment = new HsmsServerGemTransport(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = 3,
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });

        var router = new GemStreamRouter(expectedDeviceId: 3);
        router.Register(2, 41, _ => SecsItem.L(
            SecsItem.B(0x03),
            SecsItem.L(SecsItem.L(SecsItem.A("TEMP"), SecsItem.B(0x02)))));
        router.Register(2, 43, _ => SecsItem.L(
            SecsItem.B(0x01),
            SecsItem.L(SecsItem.L(SecsItem.U1(6), SecsItem.B(0x01), SecsItem.L(SecsItem.U1(11))))));
        router.Register(7, 5, _ => SecsItem.L());
        using var attachment = router.Attach(equipment);

        await equipment.StartAsync();

        await using var host = new GemHostSimulator(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = equipment.Server.Port,
            SessionId = 3,
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });

        await host.ConnectAsync();
        await host.LinktestAsync();

        var rcmd = await host.SendRemoteCommandAsync("RUN", new Dictionary<string, SecsItem> { ["TEMP"] = SecsItem.I4(-1) });
        Assert.Equal(GemHcack.InvalidParameter, rcmd.Hcack);
        var paramAck = Assert.Single(rcmd.ParameterErrors!);
        Assert.Equal("TEMP", paramAck.ParameterName);
        Assert.Equal((byte)2, paramAck.Cpack);

        var spool = await host.ConfigureSpoolingAsync([(6, [11])]);
        Assert.False(spool.Accepted);
        var streamErr = Assert.Single(spool.StreamErrors);
        Assert.Equal((byte)6, streamErr.Stream);
        Assert.Equal((byte)1, streamErr.StrAck);
        Assert.Equal([(byte)11], streamErr.Functions);

        Assert.Null(await host.UploadRecipeAsync("MISSING"));
    }

    private static void RegisterEquipmentStubs(GemStreamRouter router)
    {
        router.Register(1, 13, _ => SecsItem.L(SecsItem.B(0x00), SecsItem.L(SecsItem.A("EQ-1"), SecsItem.A("3.0.2"))));
        router.Register(1, 1, _ => SecsItem.L(SecsItem.A("EQ-1"), SecsItem.A("3.0.2")));
        router.Register(1, 15, _ => SecsItem.B(0x00));
        router.Register(1, 17, _ => SecsItem.B(0x00));
        router.Register(1, 3, _ => SecsItem.L(SecsItem.U4(42), SecsItem.A("READY")));
        router.Register(1, 11, _ => SecsItem.L(SecsItem.L(SecsItem.U4(100), SecsItem.A("ChamberTemp"), SecsItem.A("C"))));
        router.Register(2, 13, _ => SecsItem.L(SecsItem.F8(15.5)));
        router.Register(2, 15, _ => SecsItem.B(0x00));
        router.Register(2, 33, _ => SecsItem.B(0x00));
        router.Register(2, 35, _ => SecsItem.B(0x00));
        router.Register(2, 37, _ => SecsItem.B(0x00));
        router.Register(2, 41, _ => SecsItem.L(SecsItem.B(0x00), SecsItem.L()));
        router.Register(2, 43, _ => SecsItem.L(SecsItem.B(0x00), SecsItem.L()));
        router.Register(5, 3, _ => SecsItem.B(0x00));
        router.Register(6, 23, _ => SecsItem.B(0x00));
        router.Register(7, 3, _ => SecsItem.B(0x00));
        router.Register(7, 5, _ => SecsItem.L(SecsItem.A("PP01"), SecsItem.B(1, 2, 3, 4)));
        router.Register(10, 3, _ => SecsItem.B(0x00));
    }
}
