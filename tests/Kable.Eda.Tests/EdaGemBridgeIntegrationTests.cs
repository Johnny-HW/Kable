namespace Kable.Eda.Tests;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Time;
using Common.Testing.Traits;
using Kable.Eda.E125;
using Kable.Eda.E132;
using Kable.Eda.E134;
using Kable.Eda.Tests.TestHelpers;
using Kable.Gem;
using Kable.Gem.Abstractions;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class EdaGemBridgeIntegrationTests
{
    [Fact]
    public async Task AddKableEda_WithGemEngine_BridgesVariablesEventsAlarmsAndModel()
    {
        var time = TestClock.Create();
        var fakeTransport = new FakeGemTransport(deviceId: 10);

        var services = new ServiceCollection();
        services.AddSingleton<IGemTransport>(fakeTransport);
        services.AddKableGem(gem =>
        {
            gem.ModelName = "EDA-TOOL-01";
            gem.SoftwareRevision = "5.0.0";
            gem.DeviceId = 10;
            gem.TimeProvider = time;
        });
        services.AddKableEda(eda =>
        {
            eda.EquipmentId = "EDA-FAB-10";
            eda.TimeProvider = time;
            eda.E132.AllowedClients.Add(new E132ClientEntry("eda-client", "eda-secret", E132Role.Admin));
        });

        await using ServiceProvider provider = services.BuildServiceProvider();
        IGemEngine gem = provider.GetRequiredService<IGemEngine>();
        gem.Variables.RegisterDvid(3101, "ChamberTemp", SecsItemFormat.F8, defaultValue: SecsItem.F8(25.5), units: "C");
        gem.Events.RegisterEvent(new GemEventDefinition(5101, "StepStarted"));
        gem.Events.DefineReports([new GemReportDefinition(101, [3101])]).ShouldBe((byte)0);
        gem.Events.LinkEventReports([(5101, [101])]).ShouldBe((byte)0);
        gem.Alarms.RegisterAlarm(new GemAlarmDefinition(9001, "OverTemp", Code: 3));

        await gem.StartAsync();
        _ = gem.State.EstablishComm();

        EdaServiceHost host = provider.GetRequiredService<EdaServiceHost>();
        E125EquipmentModel refreshed = host.RefreshEquipmentModel();
        refreshed.RootNode.Parameters.ShouldContain(p => p.Id == "3101" && p.Name == "ChamberTemp");

        E132SessionResult session = host.EstablishSession(new E132EstablishRequest("eda-client", "eda-secret", E132Role.Admin));
        session.Succeeded.ShouldBeTrue();
        string sid = session.Session!.SessionId;

        host.GetEquipmentModelXml(sid).ShouldContain("EDA-TOOL-01", Case.Sensitive);
        host.GetEquipmentModelJson(sid).ShouldContain("EDA-TOOL-01", Case.Sensitive);

        var plan = new E134DataCollectionPlan(
            "LIVE-DCP",
            "LiveBridgePlan",
            TraceRequests: [new E134TraceRequest("TR-TEMP", ["3101"], TimeSpan.FromSeconds(1), ReportGroupSize: 1, TotalSamples: 1)],
            EventRequests: [new E134EventRequest("5101", ["3101"])],
            ExceptionRequests: [new E134ExceptionRequest("9001", IncludeCleared: true)]);

        host.DataCollection.DefinePlan(sid, plan).Succeeded.ShouldBeTrue();
        (await host.DataCollection.ActivatePlanAsync(sid, "LIVE-DCP")).Succeeded.ShouldBeTrue();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using IAsyncEnumerator<E134DataCollectionReport> reader =
            host.DataCollection.SubscribeReportsAsync(sid, "LIVE-DCP", cts.Token).GetAsyncEnumerator(cts.Token);

        // 1. Live variable trace via FakeTimeProvider
        gem.Variables.SetValue(3101, SecsItem.F8(312.5));
        time.Advance(TimeSpan.FromSeconds(1));
        (await reader.MoveNextAsync()).ShouldBeTrue();
        reader.Current.Kind.ShouldBe(E134ReportKind.Trace);
        reader.Current.TraceSamples![0].Values[0].Value.ShouldBe("312.5");

        // 2. Direct IGemEngine.TriggerEventAsync observed via EdaObservingGemTransport -> EdaGemBridge
        (await gem.TriggerEventAsync(5101, new Dictionary<GemId, SecsItem> { [3101] = SecsItem.F8(320.0) }, cts.Token)).ShouldBeTrue();
        (await reader.MoveNextAsync()).ShouldBeTrue();
        reader.Current.Kind.ShouldBe(E134ReportKind.Event);
        reader.Current.SourceId.ShouldBe("5101");
        reader.Current.EventParameters![0].Value.ShouldBe("320");

        // 3. Direct IGemEngine.SetAlarmAsync & ClearAlarmAsync observed via S5F1 bridge
        (await gem.SetAlarmAsync(9001, cts.Token)).ShouldBeTrue();
        (await reader.MoveNextAsync()).ShouldBeTrue();
        reader.Current.Kind.ShouldBe(E134ReportKind.Exception);
        reader.Current.SourceId.ShouldBe("9001");
        reader.Current.ExceptionMessage.ShouldBe("OverTemp");
        reader.Current.SeverityCode.ShouldBe(3);
        reader.Current.IsExceptionActive.ShouldBe(true);

        (await gem.ClearAlarmAsync(9001, cts.Token)).ShouldBeTrue();
        (await reader.MoveNextAsync()).ShouldBeTrue();
        reader.Current.Kind.ShouldBe(E134ReportKind.Exception);
        reader.Current.IsExceptionActive.ShouldBe(false);

        // 4. Bridge wrapper SetAlarmAsync / TriggerEventAsync does not double-publish
        (await host.GemBridge!.TriggerEventAsync(5101, ct: cts.Token)).ShouldBeTrue();
        (await reader.MoveNextAsync()).ShouldBeTrue();
        reader.Current.Kind.ShouldBe(E134ReportKind.Event);
        reader.Current.EventParameters![0].Value.ShouldBe("312.5");

        // Verify FakeGemTransport received all 4 event/alarm HSMS primaries (2x S6F11 + 2x S5F1)
        int dataReportCount = 0;
        foreach ((byte stream, byte function, _, _) in fakeTransport.SentPrimaries)
        {
            if ((stream == 6 && function == 11) || (stream == 5 && function == 1))
            {
                dataReportCount++;
            }
        }

        dataReportCount.ShouldBe(4);
    }

    [Fact]
    public async Task EdaServiceHost_StandaloneWithoutGem_GuardsModelAccessByE132Session()
    {
        var time = TestClock.Create();
        var options = new EdaOptions { EquipmentId = "STANDALONE-1", TimeProvider = time };
        options.E132.AllowedClients.Add(new E132ClientEntry("reader", "pw", E132Role.ReadOnly));

        await using var host = new EdaServiceHost(options);
        _ = Should.Throw<E134UnauthorizedException>(() => host.GetEquipmentModel("bad-session"));

        string sid = host.EstablishSession(new E132EstablishRequest("reader", "pw", E132Role.ReadOnly)).Session!.SessionId;
        E125EquipmentModel model = host.GetEquipmentModel(sid);
        model.EquipmentId.ShouldBe("STANDALONE-1");
    }
}
