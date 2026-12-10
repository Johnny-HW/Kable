namespace Kable.Gem.Tests.Acceptance;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Host;
using Kable.Gem.Models;
using Kable.Gem.States;
using Kable.Gem.Terminal;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class GemE30ComplianceTests
{
    [Fact]
    public async Task CommunicationAndControlLifecycle_HandlesEstablishRetryAndOnlineTransitions()
    {
        var fakeClock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero));
        var gemOptions = new GemOptions
        {
            DeviceId = 1,
            ModelName = "E30-EQ",
            SoftwareRevision = "3.0.2",
            EstablishCommDelay = TimeSpan.FromSeconds(10),
            TimeProvider = fakeClock
        };

        await using var pair = await GemAcceptancePair.CreateAsync(gemOptions, sessionId: 1, connectHost: false);
        pair.Host.AutoReplyAutonomousMessages = false;

        int equipS1F13Count = 0;
        var waitDelayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Engine.State.CommStateChanged += (_, e) =>
        {
            if (e.CurrentState == GemCommState.WaitDelay)
            {
                waitDelayTcs.TrySetResult();
            }
        };

        pair.Host.EstablishCommReceived += async (_, args) =>
        {
            int attempt = Interlocked.Increment(ref equipS1F13Count);
            byte commAck = attempt == 1 ? (byte)1 : (byte)0;
            await pair.Host.Client.ReplyAsync(args.RawMessage, SecsItem.L(SecsItem.B(commAck), SecsItem.L()));
        };

        await pair.Host.ConnectAsync();
        await waitDelayTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(GemCommState.WaitDelay, pair.Engine.State.CommState);

        fakeClock.Advance(TimeSpan.FromSeconds(10));
        await GemAcceptancePair.WaitUntilAsync(() => pair.Engine.State.IsCommunicating);
        Assert.Equal(2, equipS1F13Count);
        Assert.Equal(GemControlState.OnlineRemote, pair.Engine.State.ControlState);

        pair.Host.AutoReplyAutonomousMessages = true;
        var s1f14 = await pair.Host.EstablishCommAsync();
        Assert.True(s1f14.Accepted);
        Assert.Equal("E30-EQ", s1f14.ModelName);

        var onlineId = await pair.Host.AreYouThereAsync();
        Assert.Equal("E30-EQ", onlineId.ModelName);
        Assert.Equal("3.0.2", onlineId.SoftwareRevision);

        Assert.Equal((byte)0, await pair.Host.RequestOfflineAsync());
        Assert.Equal(GemControlState.HostOffline, pair.Engine.State.ControlState);
        var offlineId = await pair.Host.AreYouThereAsync();
        Assert.Equal(string.Empty, offlineId.ModelName);

        Assert.Equal((byte)0, await pair.Host.RequestOnlineAsync());
        Assert.Equal(GemControlState.OnlineRemote, pair.Engine.State.ControlState);
        Assert.Equal((byte)2, await pair.Host.RequestOnlineAsync());
    }

    [Fact]
    public async Task VariablesAndClock_SupportStatusConstantsNamelistsAndSync()
    {
        var fakeClock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero));
        var options = new GemOptions { DeviceId = 2, TimeProvider = fakeClock };
        await using var pair = await GemAcceptancePair.CreateAsync(options, sessionId: 2);

        pair.Engine.Variables.RegisterSvid(100, "ChamberTemp", SecsItemFormat.F8, () => SecsItem.F8(325.5), "C");
        pair.Engine.Variables.RegisterEcid(new GemVariableDefinition(
            Id: 200,
            Name: "PressureSetpoint",
            Format: SecsItemFormat.U4,
            Units: "mTorr",
            Kind: GemVariableKind.Ecid,
            DefaultValue: SecsItem.U4(50),
            MinValue: SecsItem.U4(10),
            MaxValue: SecsItem.U4(100)));

        var svValues = await pair.Host.RequestStatusVariablesAsync([100]);
        Assert.Equal(325.5, Assert.Single(svValues).GetF8());

        var svNamelist = await pair.Host.RequestSvNamelistAsync([100]);
        var svInfo = Assert.Single(svNamelist);
        Assert.Equal("ChamberTemp", svInfo.Name);
        Assert.Equal("C", svInfo.Units);

        var ecValues = await pair.Host.RequestEcAsync([200]);
        Assert.Equal(50u, Assert.Single(ecValues).GetU4());

        Assert.Equal((byte)0, await pair.Host.SendEcAsync(new Dictionary<GemId, SecsItem> { [200] = SecsItem.U4(75) }));
        Assert.Equal((byte)3, await pair.Host.SendEcAsync(new Dictionary<GemId, SecsItem> { [200] = SecsItem.U4(500) }));
        Assert.Equal(75u, Assert.Single(await pair.Host.RequestEcAsync([200])).GetU4());

        var s2f30 = (await pair.Host.SendRawAsync(2, 29, SecsItem.L(SecsItem.U4(200))))!.DecodeBody()!;
        Assert.Equal("PressureSetpoint", s2f30[0][1].GetString());

        var s2f18Before = (await pair.Host.SendRawAsync(2, 17))!.DecodeBody()!;
        Assert.Equal("2026121112000000", s2f18Before.GetString());

        var s2f32 = (await pair.Host.SendRawAsync(2, 31, SecsItem.A("2026122509301550")))!.DecodeBody()!;
        Assert.Equal((byte)0, s2f32.GetBytes()[0]);

        var s2f18After = (await pair.Host.SendRawAsync(2, 17))!.DecodeBody()!;
        Assert.Equal("2026122509301550", s2f18After.GetString());
    }

    [Fact]
    public async Task EventsAlarmsAndRemoteCommands_ExecuteDynamicReportsAndAcks()
    {
        await using var pair = await GemAcceptancePair.CreateAsync(sessionId: 3);
        pair.Engine.Variables.RegisterSvid(101, "WaferCount", SecsItem.U4(25), "pcs");
        pair.Engine.Variables.RegisterDvid(102, "LotId", SecsItemFormat.Ascii);
        pair.Engine.Events.RegisterEvent(new GemEventDefinition(1000, "LotStarted"));
        pair.Engine.Events.RegisterEvent(new GemEventDefinition(1001, "AlarmSetEvent"));
        pair.Engine.Alarms.RegisterAlarm(new GemAlarmDefinition(500, "OverTemp", Code: 2, SetEventId: 1001));

        pair.Engine.Commands.RegisterHandler("START", (req, _) =>
            Task.FromResult(req.Parameters.ContainsKey("LOT")
                ? new GemRemoteCommandResult(GemHcack.Acknowledge)
                : new GemRemoteCommandResult(GemHcack.InvalidParameter, [new("LOT", 1)])));

        Assert.Equal((byte)0, await pair.Host.DefineReportAsync(1, [new GemReportDefinition(10, [101, 102])]));
        Assert.Equal((byte)0, await pair.Host.LinkEventReportAsync(2, new Dictionary<GemId, IReadOnlyList<GemId>> { [1000] = [10] }));
        Assert.Equal((byte)0, await pair.Host.EnableEventsAsync(true, [1000, 1001]));

        var eventTcs = new TaskCompletionSource<GemHostEventReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Host.EventReportReceived += (_, e) =>
        {
            if (e.Ceid == 1000)
            {
                eventTcs.TrySetResult(e);
            }
        };

        Assert.True(await pair.Engine.TriggerEventAsync(1000, new Dictionary<GemId, SecsItem> { [102] = SecsItem.A("LOT-A") }));
        var ev = await eventTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(25u, ev.Reports[0].Values[0].GetU4());
        Assert.Equal("LOT-A", ev.Reports[0].Values[1].GetString());

        var s6f16 = (await pair.Host.SendRawAsync(6, 15, SecsItem.U4(1000)))!.DecodeBody()!;
        Assert.Equal(1000u, s6f16[1].GetU4());

        var alarmTcs = new TaskCompletionSource<GemHostAlarmReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Host.AlarmReportReceived += (_, a) => alarmTcs.TrySetResult(a);
        Assert.True(await pair.Engine.SetAlarmAsync(500));
        var alarm = await alarmTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(alarm.IsSet);
        Assert.Equal(new GemId(500u), alarm.AlarmId);

        var s5f6 = (await pair.Host.SendRawAsync(5, 5, SecsItem.L()))!.DecodeBody()!;
        Assert.Single(s5f6.Items);
        Assert.Equal((byte)0, await pair.Host.EnableAlarmsAsync(false, 500));
        Assert.Empty((await pair.Host.SendRawAsync(5, 7))!.DecodeBody()!.Items);

        var rcmdOk = await pair.Host.SendRemoteCommandAsync("START", new Dictionary<string, SecsItem> { ["LOT"] = SecsItem.A("L1") });
        Assert.Equal(GemHcack.Acknowledge, rcmdOk.Hcack);

        var s2f50 = (await pair.Host.SendRawAsync(2, 49, SecsItem.L(
            SecsItem.U4(1),
            SecsItem.A("CARRIER-1"),
            SecsItem.A("Carrier"),
            SecsItem.A("START"),
            SecsItem.L(SecsItem.L(SecsItem.A("LOT"), SecsItem.A("L2"))))))!.DecodeBody()!;
        Assert.Equal((byte)GemHcack.Acknowledge, s2f50[0].GetBytes()[0]);
    }

    [Fact]
    public async Task RecipesTerminalLimits_And_S9FxDefense_WorkEndToEnd()
    {
        await using var pair = await GemAcceptancePair.CreateAsync(sessionId: 4);
        pair.Engine.Variables.RegisterSvid(300, "Power", SecsItem.F8(15.0), "W");

        // Stream 7 recipes
        var s7f2 = (await pair.Host.SendRawAsync(7, 1, SecsItem.L(SecsItem.A("PP01"), SecsItem.U4(4))))!.DecodeBody()!;
        Assert.Equal((byte)0, s7f2.GetBytes()[0]);
        Assert.Equal((byte)0, await pair.Host.DownloadRecipeAsync("PP01", new byte[] { 1, 2, 3, 4 }));
        var uploaded = await pair.Host.UploadRecipeAsync("PP01");
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, uploaded!.Body.ToArray());

        var s7f24 = (await pair.Host.SendRawAsync(7, 23, SecsItem.L(
            SecsItem.A("FMT1"),
            SecsItem.A("KABLE-EQ"),
            SecsItem.A("3.0.2"),
            SecsItem.L(SecsItem.L(SecsItem.A("STEP1"), SecsItem.L(SecsItem.U4(60)))))))!.DecodeBody()!;
        Assert.Equal((byte)0, s7f24.GetBytes()[0]);
        var s7f26 = (await pair.Host.SendRawAsync(7, 25, SecsItem.A("FMT1")))!.DecodeBody()!;
        Assert.Equal("FMT1", s7f26[0].GetString());
        Assert.Equal(2, (await pair.Host.SendRawAsync(7, 19, SecsItem.L()))!.DecodeBody()!.Count);
        Assert.Equal((byte)0, (await pair.Host.SendRawAsync(7, 17, SecsItem.L(SecsItem.A("PP01"))))!.DecodeBody()!.GetBytes()[0]);

        // Stream 10 terminal single, multi-block, and S10F1 request
        GemTerminalMessageEventArgs? receivedTerm = null;
        pair.Engine.Terminal.TerminalMessageReceived += (_, e) => receivedTerm = e;
        Assert.Equal((byte)0, await pair.Host.SendTerminalDisplayAsync(1, "SINGLE"));
        Assert.Equal("SINGLE", receivedTerm!.Text);

        var s10f6 = (await pair.Host.SendRawAsync(10, 5, SecsItem.L(SecsItem.B(2), SecsItem.L(SecsItem.A("L1"), SecsItem.A("L2")))))!.DecodeBody()!;
        Assert.Equal((byte)0, s10f6.GetBytes()[0]);
        Assert.True(receivedTerm.IsMultiBlock);

        var hostTermTcs = new TaskCompletionSource<GemHostTerminalRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Host.TerminalRequestReceived += (_, t) => hostTermTcs.TrySetResult(t);
        Assert.Equal((byte)0, await pair.Engine.SendTerminalRequestAsync(1, "ACK OPERATOR"));
        Assert.Equal("ACK OPERATOR", (await hostTermTcs.Task.WaitAsync(TimeSpan.FromSeconds(5))).Text);

        // Stream 2 limits S2F45-S2F48
        var s2f46 = (await pair.Host.SendRawAsync(2, 45, SecsItem.L(
            SecsItem.U4(1),
            SecsItem.L(SecsItem.L(SecsItem.U4(300), SecsItem.L(SecsItem.L(SecsItem.B(1), SecsItem.L(SecsItem.F8(50.0), SecsItem.F8(10.0)))))))))!.DecodeBody()!;
        Assert.Equal((byte)0, s2f46[0].GetBytes()[0]);
        var s2f48 = (await pair.Host.SendRawAsync(2, 47, SecsItem.L(SecsItem.U4(300))))!.DecodeBody()!;
        Assert.Equal(50.0, s2f48[0][1][3][0][1].GetF8());
        Assert.Equal(GemLimitZone.AboveUpper, Assert.Single(pair.Engine.Limits.Evaluate(300, 60.0)).CurrentZone);

        // S9F3 (unknown stream), S9F5 (unknown function), S9F7 (illegal data)
        var s9Errors = new List<byte>();
        var allS9Tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Host.S9ErrorReceived += (_, err) =>
        {
            lock (s9Errors)
            {
                s9Errors.Add(err.Function);
                if (s9Errors.Count >= 3)
                {
                    allS9Tcs.TrySetResult();
                }
            }
        };

        await pair.Host.SendRawAsync(99, 1, replyExpected: false);
        await pair.Host.SendRawAsync(1, 99, replyExpected: false);
        await pair.Host.SendRawAsync(1, 3, SecsItem.A("BAD"), replyExpected: false);
        await allS9Tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([(byte)3, (byte)5, (byte)7], s9Errors);
    }
}
