namespace Kable.Eda.Tests;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Eda.E125;
using Kable.Eda.E132;
using Kable.Eda.E134;
using Kable.Eda.Tests.TestHelpers;
using Kable.Gem;
using Kable.Gem.Abstractions;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class EdaGemBridgeIntegrationTests
{
    [Fact]
    public async Task AddKableEda_WithGemEngine_BridgesVariablesEventsAlarmsAndModel()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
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
        Assert.Equal(0, gem.Events.DefineReports([new GemReportDefinition(101, [3101])]));
        Assert.Equal(0, gem.Events.LinkEventReports([(5101, [101])]));
        gem.Alarms.RegisterAlarm(new GemAlarmDefinition(9001, "OverTemp", Code: 3));

        await gem.StartAsync();
        _ = gem.State.EstablishComm();

        EdaServiceHost host = provider.GetRequiredService<EdaServiceHost>();
        E125EquipmentModel refreshed = host.RefreshEquipmentModel();
        Assert.Contains(refreshed.RootNode.Parameters, p => p.Id == "3101" && p.Name == "ChamberTemp");

        E132SessionResult session = host.EstablishSession(new E132EstablishRequest("eda-client", "eda-secret", E132Role.Admin));
        Assert.True(session.Succeeded);
        string sid = session.Session!.SessionId;

        Assert.Contains("EDA-TOOL-01", host.GetEquipmentModelXml(sid), StringComparison.Ordinal);
        Assert.Contains("EDA-TOOL-01", host.GetEquipmentModelJson(sid), StringComparison.Ordinal);

        var plan = new E134DataCollectionPlan(
            "LIVE-DCP",
            "LiveBridgePlan",
            TraceRequests: [new E134TraceRequest("TR-TEMP", ["3101"], TimeSpan.FromSeconds(1), ReportGroupSize: 1, TotalSamples: 1)],
            EventRequests: [new E134EventRequest("5101", ["3101"])],
            ExceptionRequests: [new E134ExceptionRequest("9001", IncludeCleared: true)]);

        Assert.True(host.DataCollection.DefinePlan(sid, plan).Succeeded);
        Assert.True((await host.DataCollection.ActivatePlanAsync(sid, "LIVE-DCP")).Succeeded);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using IAsyncEnumerator<E134DataCollectionReport> reader =
            host.DataCollection.SubscribeReportsAsync(sid, "LIVE-DCP", cts.Token).GetAsyncEnumerator(cts.Token);

        // 1. Live variable trace via FakeTimeProvider
        gem.Variables.SetValue(3101, SecsItem.F8(312.5));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(E134ReportKind.Trace, reader.Current.Kind);
        Assert.Equal("312.5", reader.Current.TraceSamples![0].Values[0].Value);

        // 2. Direct IGemEngine.TriggerEventAsync observed via EdaObservingGemTransport -> EdaGemBridge
        Assert.True(await gem.TriggerEventAsync(5101, new Dictionary<GemId, SecsItem> { [3101] = SecsItem.F8(320.0) }, cts.Token));
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(E134ReportKind.Event, reader.Current.Kind);
        Assert.Equal("5101", reader.Current.SourceId);
        Assert.Equal("320", reader.Current.EventParameters![0].Value);

        // 3. Direct IGemEngine.SetAlarmAsync & ClearAlarmAsync observed via S5F1 bridge
        Assert.True(await gem.SetAlarmAsync(9001, cts.Token));
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(E134ReportKind.Exception, reader.Current.Kind);
        Assert.Equal("9001", reader.Current.SourceId);
        Assert.Equal("OverTemp", reader.Current.ExceptionMessage);
        Assert.Equal(3, reader.Current.SeverityCode);
        Assert.True(reader.Current.IsExceptionActive);

        Assert.True(await gem.ClearAlarmAsync(9001, cts.Token));
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(E134ReportKind.Exception, reader.Current.Kind);
        Assert.False(reader.Current.IsExceptionActive);

        // 4. Bridge wrapper SetAlarmAsync / TriggerEventAsync does not double-publish
        Assert.True(await host.GemBridge!.TriggerEventAsync(5101, ct: cts.Token));
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(E134ReportKind.Event, reader.Current.Kind);
        Assert.Equal("312.5", reader.Current.EventParameters![0].Value);

        // Verify FakeGemTransport received all 4 event/alarm HSMS primaries (2x S6F11 + 2x S5F1)
        int dataReportCount = 0;
        foreach ((byte stream, byte function, _, _) in fakeTransport.SentPrimaries)
        {
            if ((stream == 6 && function == 11) || (stream == 5 && function == 1))
            {
                dataReportCount++;
            }
        }

        Assert.Equal(4, dataReportCount);
    }

    [Fact]
    public async Task EdaServiceHost_StandaloneWithoutGem_GuardsModelAccessByE132Session()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var options = new EdaOptions { EquipmentId = "STANDALONE-1", TimeProvider = time };
        options.E132.AllowedClients.Add(new E132ClientEntry("reader", "pw", E132Role.ReadOnly));

        await using var host = new EdaServiceHost(options);
        _ = Assert.Throws<E134UnauthorizedException>(() => host.GetEquipmentModel("bad-session"));

        string sid = host.EstablishSession(new E132EstablishRequest("reader", "pw", E132Role.ReadOnly)).Session!.SessionId;
        E125EquipmentModel model = host.GetEquipmentModel(sid);
        Assert.Equal("STANDALONE-1", model.EquipmentId);
    }
}
