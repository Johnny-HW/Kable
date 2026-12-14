namespace Kable.Gem.Tests.G1;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Alarms;
using Kable.Gem.Data;
using Kable.Gem.Events;
using Kable.Gem.Models;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemAlarmManagerTests
{
    [Fact]
    public void SetAndClearAlarm_TracksStateAndBuildsS5F1Body()
    {
        var alarms = new GemAlarmManager();
        alarms.RegisterAlarm(new GemAlarmDefinition(10, "OverTemp", Code: 0x05, SetEventId: 1001, ClearEventId: 1002));

        alarms.IsAlarmSet(10).ShouldBeFalse();
        alarms.IsAlarmEnabled(10).ShouldBeTrue();

        alarms.SetAlarm(10).ShouldBeTrue();
        alarms.SetAlarm(10).ShouldBeFalse();
        alarms.IsAlarmSet(10).ShouldBeTrue();
        alarms.GetSetAlarmIds().ShouldBe(new GemId[] { 10u });

        SecsItem setBody = alarms.BuildS5F1Body(10, isSet: true);
        setBody.Count.ShouldBe(3);
        setBody[0].GetBytes()[0].ShouldBe((byte)0x85);
        setBody[1].GetU4().ShouldBe((uint)10);
        setBody[2].GetString().ShouldBe("OverTemp");

        alarms.ClearAlarm(10).ShouldBeTrue();
        alarms.ClearAlarm(10).ShouldBeFalse();
        alarms.IsAlarmSet(10).ShouldBeFalse();
        alarms.GetSetAlarmIds().ShouldBeEmpty();

        SecsItem clearBody = alarms.BuildS5F1Body(10, isSet: false);
        clearBody[0].GetBytes()[0].ShouldBe((byte)0x05);
    }

    [Fact]
    public void S5F3_S5F5_S5F7_ManageEnableStateAndListAlarms()
    {
        var alarms = new GemAlarmManager();
        alarms.RegisterAlarm(new GemAlarmDefinition(1, "VacuumLow", Code: 0x03));
        alarms.RegisterAlarm(new GemAlarmDefinition(2, "DoorOpen", Code: 0x01));
        alarms.SetAlarm(1);

        // Disable alarm 2 via S5F3
        SecsItem ackDisable = alarms.HandleS5F3(SecsItem.L(SecsItem.B(0x00), SecsItem.U4(2)));
        ackDisable.GetBytes()[0].ShouldBe((byte)0);
        alarms.IsAlarmEnabled(2).ShouldBeFalse();
        alarms.IsAlarmEnabled(1).ShouldBeTrue();

        // Unknown ALID -> ACKC5 1
        SecsItem ackUnknown = alarms.HandleS5F3(SecsItem.L(SecsItem.B(0x80), SecsItem.U4(999)));
        ackUnknown.GetBytes()[0].ShouldBe((byte)1);

        // S5F7 List Enabled Alarms -> only alarm 1
        SecsItem s5f8 = alarms.HandleS5F7();
        s5f8.Items.ShouldHaveSingleItem();
        s5f8[0][0].GetBytes()[0].ShouldBe((byte)0x83);
        s5f8[0][1].GetU4().ShouldBe((uint)1);
        s5f8[0][2].GetString().ShouldBe("VacuumLow");

        // S5F5 List specific ALIDs (including unknown)
        SecsItem s5f6Specific = alarms.HandleS5F5(SecsItem.U4(2, 999));
        s5f6Specific.Count.ShouldBe(2);
        s5f6Specific[0][1].GetU4().ShouldBe((uint)2);
        s5f6Specific[0][2].GetString().ShouldBe("DoorOpen");
        s5f6Specific[1][0].GetBytes()[0].ShouldBe((byte)0x00);
        s5f6Specific[1][2].GetString().ShouldBe(string.Empty);

        // S5F5 empty -> all alarms
        SecsItem s5f6All = alarms.HandleS5F5(SecsItem.U4());
        s5f6All.Count.ShouldBe(2);

        // S5F3 with ALID 0 enables all
        (alarms.HandleS5F3(SecsItem.L(SecsItem.B(0x80), SecsItem.U4(0))).GetBytes()[0]).ShouldBe((byte)0);
        alarms.HandleS5F7().Count.ShouldBe(2);
    }

    [Fact]
    public async Task SetAndClearAlarmAsync_SendsS5F1WhenEnabledAndTriggersLinkedEvents()
    {
        var vars = new GemVariableRegistry();
        var events = new GemEventManager(vars);
        events.RegisterEvent(new GemEventDefinition(1001, "AlarmSetEvent"));
        events.RegisterEvent(new GemEventDefinition(1002, "AlarmClearEvent"));

        var alarms = new GemAlarmManager();
        alarms.RegisterAlarm(new GemAlarmDefinition(5, "RfFault", Code: 0x02, SetEventId: 1001, ClearEventId: 1002));

        var transport = new StubGemTransport();

        (await alarms.SetAlarmAsync(5, transport, events)).ShouldBeTrue();
        transport.Sent.Count.ShouldBe(2);
        ((transport.Sent[0].Stream, transport.Sent[0].Function)).ShouldBe(((byte)5, (byte)1));
        ((transport.Sent[1].Stream, transport.Sent[1].Function)).ShouldBe(((byte)6, (byte)11));

        // Disable alarm -> S5F1 suppressed, but linked event still fires on clear
        alarms.HandleS5F3(SecsItem.L(SecsItem.B(0x00), SecsItem.U4(5)));
        (await alarms.ClearAlarmAsync(5, transport, events)).ShouldBeTrue();
        transport.Sent.Count.ShouldBe(3);
        ((transport.Sent[2].Stream, transport.Sent[2].Function)).ShouldBe(((byte)6, (byte)11));
    }

    [Fact]
    public void MalformedAlarmBodies_ThrowFormatException()
    {
        var alarms = new GemAlarmManager();
        Should.Throw<FormatException>(() => alarms.HandleS5F3(SecsItem.U4(1)));
        Should.Throw<FormatException>(() => alarms.HandleS5F5(SecsItem.F8(1.0)));
        Should.Throw<KeyNotFoundException>(() => alarms.SetAlarm(404));
    }

    private sealed class StubGemTransport : IGemTransport
    {
        public bool IsSelected => true;
        public ushort DeviceId => 1;
        public List<(byte Stream, byte Function, SecsItem? Body)> Sent { get; } = [];

        public event EventHandler<HsmsMessage>? PrimaryMessageReceived { add { } remove { } }
        public event EventHandler<bool>? SelectedChanged { add { } remove { } }

        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<HsmsMessage?> SendPrimaryAsync(byte stream, byte function, SecsItem? body = null, bool replyExpected = true, CancellationToken ct = default)
        {
            Sent.Add((stream, function, body));
            return Task.FromResult<HsmsMessage?>(null);
        }

        public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task SendS9ErrorAsync(HsmsMessage offending, byte s9Function, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
