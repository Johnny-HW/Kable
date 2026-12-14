namespace Kable.Gem.Tests.Modeling;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Dialects;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemModelApplierTests
{
    public static TheoryData<string, GemIdFormat, GemClockFormat, int, GemId, GemId, GemId, GemId, GemId> EngineIntegrationProfiles()
    {
        var data = new TheoryData<string, GemIdFormat, GemClockFormat, int, GemId, GemId, GemId, GemId, GemId>();

        data.Add(
            """
            profile: Fab200mm
            modelName: ETCH-200
            softwareRevision: 1.4.0
            deviceId: 5
            dialect:
              StrictDeviceIdValidation: true
            svids:
              - id: 101
                name: ChamberPressure
                format: F8
                units: mTorr
                default: 12.5
            dvids:
              - id: 102
                name: WaferId
                format: A
                default: W01
            ecids:
              - id: 201
                name: MaxRetry
                format: U2
                units: count
                min: 1
                max: 10
                default: 3
            ceids:
              - id: 301
                name: ProcessStarted
              - id: 302
                name: AlarmTriggered
            reports:
              - rptid: 401
                vids: [101, 102]
            eventLinks:
              - ceid: 301
                rptids: [401]
            alarms:
              - id: 501
                text: PressureHigh
                code: 2
                setEventId: 302
            remoteCommands:
              - name: START_PROCESS
                parameters: [RECIPE]
            roles:
              E30.ProcessState: 101
              E87.Event.CarrierArrived: 301
            """,
            GemIdFormat.U2,
            GemClockFormat.Format12,
            12,
            101u,
            201u,
            301u,
            401u,
            501u);

        data.Add(
            """
            profile: Fab300mm
            modelName: LITHO-300
            softwareRevision: 2.0.0
            deviceId: 9
            dialect:
              IdFormat: Ascii
              ClockFormat: Format16
              S6F11RequireReply: false
            svids:
              - id: VID_PRESSURE
                name: ChamberPressure
                format: F8
                units: mTorr
                default: 12.5
            dvids:
              - id: VID_WAFER
                name: WaferId
                format: A
                default: W01
            ecids:
              - id: ECID_RETRY
                name: MaxRetry
                format: U2
                units: count
                min: 1
                max: 10
                default: 3
            ceids:
              - id: CEID_PROC_START
                name: ProcessStarted
              - id: CEID_ALARM_SET
                name: AlarmTriggered
            reports:
              RPT_PROC: [VID_PRESSURE, VID_WAFER]
            eventLinks:
              CEID_PROC_START: [RPT_PROC]
            alarms:
              - id: ALID_PRESSURE
                text: PressureHigh
                code: 2
                setEventId: CEID_ALARM_SET
            remoteCommands:
              - name: START_PROCESS
                parameters: [RECIPE]
            roles:
              E30.ProcessState: VID_PRESSURE
              E87.Event.CarrierArrived: CEID_PROC_START
            """,
            GemIdFormat.Ascii,
            GemClockFormat.Format16,
            16,
            "VID_PRESSURE",
            "ECID_RETRY",
            "CEID_PROC_START",
            "RPT_PROC",
            "ALID_PRESSURE");

        return data;
    }

    [Theory]
    [MemberData(nameof(EngineIntegrationProfiles))]
    public async Task Apply_ConfiguresGemEngineVariablesEventsAlarmsCommandsAndRoles(
        string yaml,
        GemIdFormat expectedIdFormat,
        GemClockFormat expectedClockFormat,
        int expectedClockLength,
        GemId svid,
        GemId ecid,
        GemId ceid,
        GemId rptid,
        GemId alid)
    {
        GemModelDocument doc = GemModelYamlLoader.Load(yaml);
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 15, 8, 30, 45, 250, TimeSpan.Zero));
        GemOptions baseOptions = GemModelApplier.CreateOptions(doc);
        baseOptions.RegisterDevelopmentDefaults = false;
        baseOptions.TimeProvider = fakeTime;

        await using var transport = new NullGemTransport(baseOptions.DeviceId);
        await using var engine = new GemEngine(transport, baseOptions);

        GemModelApplyResult applied = GemModelApplier.Apply(doc, engine);
        engine.State.EnableComm();
        engine.State.OnTransportSelected();
        engine.State.EstablishComm();
        engine.State.GoRemote();

        engine.Options.Dialect.IdFormat.ShouldBe(expectedIdFormat);
        engine.Clock.ClockFormat.ShouldBe(expectedClockFormat);
        engine.Clock.FormatTime().Length.ShouldBe(expectedClockLength);
        engine.Router.ValidateDeviceId.ShouldBe(doc.Dialect?.StrictDeviceIdValidation ?? false);
        engine.Router.ExpectedDeviceId.ShouldBe(doc.DeviceId);
        applied.EventLinkCount.ShouldBe(1);
        applied.RoleBindingCount.ShouldBe(2);

        (engine.Roles.TryGetId(GemSemanticRoles.ProcessState, out GemId boundProcessState)).ShouldBeTrue();
        boundProcessState.ShouldBe(svid);
        (engine.Roles.TryGetId(GemSemanticRoles.E87.CarrierArrived, out GemId boundCarrierArrived)).ShouldBeTrue();
        boundCarrierArrived.ShouldBe(ceid);

        (engine.Variables.TryGetValue(svid, out SecsItem? svVal)).ShouldBeTrue();
        svVal!.GetF8().ShouldBe(12.5);

        (engine.Variables.TrySetEcidBatch([(ecid, SecsItem.U2(7))])).ShouldBe((byte)0);
        (engine.Variables.TrySetEcidBatch([(ecid, SecsItem.U2(99))])).ShouldBe((byte)3);

        engine.Events.GetLinkedReportIds(ceid).ShouldBe(new GemId[] { rptid });
        (await engine.TriggerEventAsync(ceid)).ShouldBeTrue();
        var eventMsg = transport.Sent.ShouldHaveSingleItem();
        eventMsg.Stream.ShouldBe((byte)6);
        eventMsg.Function.ShouldBe((byte)11);
        eventMsg.ReplyExpected.ShouldBe(doc.ResolveDialect().S6F11RequireReply);
        SecsItemFormat expectedSecsIdFormat = expectedIdFormat == GemIdFormat.U2
            ? SecsItemFormat.U2
            : expectedIdFormat == GemIdFormat.U4
                ? SecsItemFormat.U4
                : SecsItemFormat.Ascii;
        eventMsg.Body![1].Format.ShouldBe(expectedSecsIdFormat);

        (await engine.SetAlarmAsync(alid)).ShouldBeTrue();
        engine.Alarms.IsAlarmSet(alid).ShouldBeTrue();

        GemRemoteCommandResult okCmd = await engine.Commands.ExecuteAsync(
            new GemRemoteCommandRequest(
                "START_PROCESS",
                new Dictionary<string, SecsItem>(StringComparer.Ordinal) { ["RECIPE"] = SecsItem.A("REC_1") }));
        okCmd.Hcack.ShouldBe(GemHcack.Acknowledge);

        GemRemoteCommandResult badParamCmd = await engine.Commands.ExecuteAsync(
            new GemRemoteCommandRequest(
                "START_PROCESS",
                new Dictionary<string, SecsItem>(StringComparer.Ordinal) { ["UNKNOWN_PARAM"] = SecsItem.A("X") }));
        badParamCmd.Hcack.ShouldBe(GemHcack.InvalidParameter);
    }

    [Fact]
    public async Task Apply_ThrowsGemModelValidationExceptionWhenDocumentIsInvalid()
    {
        const string invalidYaml = """
            profile: Fab200mm
            svids:
              - id: 80000
                name: TooBigForU2
                format: U4
            """;

        GemModelDocument doc = GemModelYamlLoader.Load(invalidYaml);
        await using var transport = new NullGemTransport(1);
        await using var engine = new GemEngine(transport, new GemOptions { RegisterDevelopmentDefaults = false });

        var ex = Should.Throw<GemModelValidationException>(() => GemModelApplier.Apply(doc, engine));
        ex.ValidationResult.Diagnostics.ShouldContain(d => d.Code == "GEM_MODEL_ID_OVERFLOW");
    }

    private sealed class NullGemTransport(ushort deviceId) : IGemTransport
    {
        public bool IsSelected => true;
        public ushort DeviceId => deviceId;
        public List<(byte Stream, byte Function, SecsItem? Body, bool ReplyExpected)> Sent { get; } = [];

        public event EventHandler<HsmsMessage>? PrimaryMessageReceived
        {
            add { }
            remove { }
        }

        public event EventHandler<bool>? SelectedChanged
        {
            add { }
            remove { }
        }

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
