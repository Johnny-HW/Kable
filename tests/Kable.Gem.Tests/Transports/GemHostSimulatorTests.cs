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
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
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
        host.IsConnected.ShouldBeTrue();
        host.IsSelected.ShouldBeTrue();

        var s1f14 = await host.EstablishCommAsync();
        s1f14.Accepted.ShouldBeTrue();
        s1f14.ModelName.ShouldBe("EQ-1");
        s1f14.SoftwareRevision.ShouldBe("3.0.2");

        var s1f2 = await host.AreYouThereAsync();
        s1f2.ModelName.ShouldBe("EQ-1");
        s1f2.SoftwareRevision.ShouldBe("3.0.2");

        (await host.RequestOfflineAsync()).ShouldBe((byte)0);
        (await host.RequestOnlineAsync()).ShouldBe((byte)0);

        var svs = await host.RequestStatusVariablesAsync([100, 101]);
        svs.Count.ShouldBe(2);
        svs[0].GetU4().ShouldBe(42u);
        svs[1].GetString().ShouldBe("READY");

        var namelist = await host.RequestSvNamelistAsync([100]);
        var svInfo = namelist.ShouldHaveSingleItem();
        svInfo.Id.ShouldBe(new GemId(100u));
        svInfo.Name.ShouldBe("ChamberTemp");
        svInfo.Units.ShouldBe("C");

        var ecs = await host.RequestEcAsync([200]);
        ecs.ShouldHaveSingleItem().GetF8().ShouldBe(15.5);

        (await host.SendEcAsync(new Dictionary<GemId, SecsItem> { [200] = SecsItem.F8(22.5) })).ShouldBe((byte)0);
        (await host.DefineReportAsync(1, [new GemReportDefinition(10, [100, 101])])).ShouldBe((byte)0);
        (await host.LinkEventReportAsync(2, new Dictionary<GemId, IReadOnlyList<GemId>> { [1000] = [10] })).ShouldBe((byte)0);
        (await host.EnableEventsAsync(true, [1000])).ShouldBe((byte)0);

        var rcmd = await host.SendRemoteCommandAsync("START", new Dictionary<string, SecsItem> { ["LOT"] = SecsItem.A("L01") });
        rcmd.Hcack.ShouldBe(GemHcack.Acknowledge);

        var spoolCfg = await host.ConfigureSpoolingAsync([(6, [11]), (5, [1])]);
        spoolCfg.Accepted.ShouldBeTrue();

        (await host.EnableAlarmsAsync(true, 500)).ShouldBe((byte)0);
        (await host.PurgeOrTransmitSpoolAsync(0)).ShouldBe((byte)0);
        (await host.DownloadRecipeAsync("PP01", new byte[] { 1, 2, 3, 4 })).ShouldBe((byte)0);

        var uploaded = await host.UploadRecipeAsync("PP01");
        uploaded.ShouldNotBeNull();
        uploaded!.Ppid.ShouldBe("PP01");
        uploaded.Body.ToArray().ShouldBe(new byte[] { 1, 2, 3, 4 });

        (await host.SendTerminalDisplayAsync(0, "HELLO")).ShouldBe((byte)0);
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
        s1f14.ShouldNotBeNull();
        s1f14!.DecodeBody()![0].GetBytes()[0].ShouldBe((byte)0x00);
        var est = await establishTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        est.ModelName.ShouldBe("EQ-2");
        est.SoftwareRevision.ShouldBe("1.0");

        // Equipment -> Host S6F11
        var s6f12 = await equipment.SendPrimaryAsync(
            6,
            11,
            SecsItem.L(
                SecsItem.U4(7),
                SecsItem.U4(1000),
                SecsItem.L(SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(99))))));
        s6f12.ShouldNotBeNull();
        s6f12!.DecodeBody()!.GetBytes()[0].ShouldBe((byte)0x00);
        var ev = await eventTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ev.DataId.ShouldBe(7u);
        ev.Ceid.ShouldBe(new GemId(1000u));
        ev.Reports.ShouldHaveSingleItem();
        ev.Reports[0].Rptid.ShouldBe(new GemId(10u));
        ev.Reports[0].Values[0].GetU4().ShouldBe(99u);

        // Equipment -> Host S5F1
        var s5f2 = await equipment.SendPrimaryAsync(
            5,
            1,
            SecsItem.L(SecsItem.B(0x81), SecsItem.U4(500), SecsItem.A("OVERTEMP")));
        s5f2.ShouldNotBeNull();
        s5f2!.DecodeBody()!.GetBytes()[0].ShouldBe((byte)0x00);
        var alarm = await alarmTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        alarm.IsSet.ShouldBeTrue();
        alarm.AlarmId.ShouldBe(new GemId(500u));
        alarm.Text.ShouldBe("OVERTEMP");

        // Equipment -> Host S10F1
        var s10f2 = await equipment.SendPrimaryAsync(
            10,
            1,
            SecsItem.L(SecsItem.B(0x01), SecsItem.A("OPERATOR CHECK")));
        s10f2.ShouldNotBeNull();
        s10f2!.DecodeBody()!.GetBytes()[0].ShouldBe((byte)0x00);
        var term = await terminalTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        term.TerminalId.ShouldBe((byte)1);
        term.Text.ShouldBe("OPERATOR CHECK");

        // Host -> Equipment S1F99 -> Equipment Router sends S9F5 -> Host S9ErrorReceived
        var router = new GemStreamRouter(expectedDeviceId: 2);
        router.Register(1, 1, _ => SecsItem.L());
        using var routerAttachment = router.Attach(equipment);

        await host.SendRawAsync(1, 99, replyExpected: false);
        var s9 = await s9Tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        s9.Function.ShouldBe((byte)5);
        s9.OffendingHeader.ShouldNotBeNull();
        s9.OffendingHeader!.Value.Stream.ShouldBe((byte)1);
        s9.OffendingHeader!.Value.Function.ShouldBe((byte)99);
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
        rcmd.Hcack.ShouldBe(GemHcack.InvalidParameter);
        var paramAck = rcmd.ParameterErrors!.ShouldHaveSingleItem();
        paramAck.ParameterName.ShouldBe("TEMP");
        paramAck.Cpack.ShouldBe((byte)2);

        var spool = await host.ConfigureSpoolingAsync([(6, [11])]);
        spool.Accepted.ShouldBeFalse();
        var streamErr = spool.StreamErrors.ShouldHaveSingleItem();
        streamErr.Stream.ShouldBe((byte)6);
        streamErr.StrAck.ShouldBe((byte)1);
        streamErr.Functions.ShouldBe([(byte)11]);

        (await host.UploadRecipeAsync("MISSING")).ShouldBeNull();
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
