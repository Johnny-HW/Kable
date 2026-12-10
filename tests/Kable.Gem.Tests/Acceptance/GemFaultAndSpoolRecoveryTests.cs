namespace Kable.Gem.Tests.Acceptance;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Gem;
using Kable.Gem.Host;
using Kable.Gem.Models;
using Kable.Gem.Spooling;
using Kable.Gem.States;
using Kable.Gem.Transports;
using Kable.Hsms;
using Kable.Hsms.Codecs;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Kable.Testing.Faults;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class GemFaultAndSpoolRecoveryTests
{
    [Fact]
    public async Task SqliteWalPowerLossSpoolRecovery_PersistsAcrossRestartAndTransmitsInOrder()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "kable-gem-e30-spool", Guid.NewGuid().ToString("N"));
        string dbPath = Path.Combine(tempDir, "gem_spool.db");

        try
        {
            var options = new GemOptions
            {
                DeviceId = 10,
                ModelName = "SPOOL-EQ",
                SoftwareRevision = "3.0.2",
                SpoolDatabasePath = dbPath,
                MaxSpoolCount = 100
            };

            int port;
            await using (var pair = await GemAcceptancePair.CreateAsync(options, sessionId: 10))
            {
                port = pair.Transport.Server.Port;
                ConfigureSampleEventsAndAlarms(pair.Engine);

                var cfg = await pair.Host.ConfigureSpoolingAsync([(6, [11]), (5, [1])]);
                Assert.True(cfg.Accepted);

                await pair.Host.DisconnectAsync();
                await GemAcceptancePair.WaitUntilAsync(() => !pair.Engine.State.IsCommunicating);

                Assert.True(await pair.Engine.TriggerEventAsync(1000, new Dictionary<GemId, SecsItem> { [101] = SecsItem.U4(1) }));
                Assert.True(await pair.Engine.SetAlarmAsync(500));
                Assert.True(await pair.Engine.TriggerEventAsync(1000, new Dictionary<GemId, SecsItem> { [101] = SecsItem.U4(2) }));
                Assert.True(await pair.Engine.ClearAlarmAsync(500));

                Assert.Equal(GemSpoolState.Active, pair.Engine.State.SpoolState);
            }

            // Simulate process restart with a brand new GemEngine pointing at the same SQLite WAL database
            var restartedOptions = new GemOptions
            {
                DeviceId = 10,
                ModelName = "SPOOL-EQ",
                SoftwareRevision = "3.0.2",
                SpoolDatabasePath = dbPath,
                MaxSpoolCount = 100
            };
            await using var transport2 = new HsmsServerGemTransport(new HsmsOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                SessionId = 10,
                T3ReplyTimeout = TimeSpan.FromSeconds(5),
                T7NotSelectedTimeout = TimeSpan.FromSeconds(10)
            });
            await using var engine2 = new GemEngine(transport2, restartedOptions, ownsTransport: false);
            ConfigureSampleEventsAndAlarms(engine2);
            await engine2.StartAsync();

            Assert.Equal(GemSpoolState.Active, engine2.State.SpoolState);

            var receivedOrder = new List<string>();
            var doneTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var host2 = new GemHostSimulator(new HsmsOptions
            {
                Host = "127.0.0.1",
                Port = transport2.Server.Port,
                SessionId = 10,
                T3ReplyTimeout = TimeSpan.FromSeconds(5),
                T5ConnectSeparation = TimeSpan.Zero
            });

            host2.EventReportReceived += (_, e) =>
            {
                lock (receivedOrder)
                {
                    uint val = e.Reports.Count > 0 && e.Reports[0].Values.Count > 0
                        ? e.Reports[0].Values[0].GetU4()
                        : e.Ceid.NumericValue;
                    receivedOrder.Add($"S6F11:{e.Ceid}:{val}");
                    if (receivedOrder.Count >= 4)
                    {
                        doneTcs.TrySetResult();
                    }
                }
            };
            host2.AlarmReportReceived += (_, a) =>
            {
                lock (receivedOrder)
                {
                    receivedOrder.Add($"S5F1:{a.AlarmId}:{(a.IsSet ? "SET" : "CLR")}");
                    if (receivedOrder.Count >= 4)
                    {
                        doneTcs.TrySetResult();
                    }
                }
            };

            await GemAcceptancePair.ConnectAndWaitAsync(engine2, host2);

            // While spool is active, newly fired events also preserve FIFO order behind persisted rows
            Assert.Equal((byte)0, await host2.PurgeOrTransmitSpoolAsync(0));
            await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await engine2.Spooling.WaitForTransmitIdleAsync();

            Assert.Equal(
                ["S6F11:1000:1", "S5F1:500:SET", "S6F11:1000:2", "S5F1:500:CLR"],
                receivedOrder);
            Assert.Equal(GemSpoolState.Inactive, engine2.State.SpoolState);
            string walPath = dbPath + "-wal";
            if (File.Exists(walPath))
            {
                Assert.Equal(0L, new FileInfo(walPath).Length);
            }
            _ = port;
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { }
            }
        }
    }

    [Fact]
    public async Task FaultInjection_DribbleOneByte_And_HalfOpenReset_TriggersSpooling()
    {
        var dribble = new DribbleFaultPlan(chunkSize: 1, yieldBetweenChunks: false);
        var tcpReset = HalfOpenBlackholeFaultPlan.TcpResetAfterBytes(256, FaultDirection.Outbound);
        await using var faultContext = new FaultInjectionConnectionContext(tcpReset, dribble);
        await using var listener = new FaultServerListener();
        listener.EnqueuePeer(faultContext);

        var hsmsOptions = new HsmsOptions
        {
            SessionId = 7,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(10)
        };
        await using var server = new HsmsServer(listener, hsmsOptions);
        await using var transport = new HsmsServerGemTransport(server, deviceId: 7, ownsServer: false);
        await using var spoolStore = new InMemoryGemSpoolStore();
        await using var engine = new GemEngine(
            transport,
            new GemOptions { DeviceId = 7 },
            spoolStore: spoolStore);

        engine.Variables.RegisterDvid(101, "Seq", SecsItemFormat.U4);
        engine.Events.RegisterEvent(new GemEventDefinition(1000, "FaultEvent"));
        engine.Alarms.RegisterAlarm(new GemAlarmDefinition(500, "FaultAlarm"));
        await engine.StartAsync();

        var session = new KableSession<HsmsMessage>(
            new FaultInjectionConnectionFactory(faultContext),
            new HsmsCodec(t8NetworkIntercharacterTimeout: TimeSpan.FromSeconds(10)));
        await using var host = new GemHostSimulator(new HsmsClient(session, hsmsOptions), ownsClient: true);

        await GemAcceptancePair.ConnectAndWaitAsync(engine, host);

        var spoolCfg = await host.ConfigureSpoolingAsync([(6, [11]), (5, [1])]);
        Assert.True(spoolCfg.Accepted);
        var id = await host.AreYouThereAsync();
        Assert.Equal("Kable.Gem", id.ModelName);
        Assert.True(dribble.InboundChunksEmitted > 20);
        Assert.True(dribble.OutboundChunksEmitted > 20);

        // Exceed 256 outbound bytes to trigger TCP RST mid-transfer
        await Assert.ThrowsAnyAsync<Exception>(() => host.DownloadRecipeAsync("BIG", new byte[512]));
        await GemAcceptancePair.WaitUntilAsync(() => !engine.State.IsCommunicating);
        Assert.True(tcpReset.ResetInjected);

        Assert.True(await engine.TriggerEventAsync(1000, new Dictionary<GemId, SecsItem> { [101] = SecsItem.U4(42) }));
        Assert.True(await engine.SetAlarmAsync(500));

        var stats = await spoolStore.GetStatsAsync();
        Assert.Equal(2, stats.Count);
        Assert.Equal(GemSpoolState.Active, engine.State.SpoolState);
    }

    [Fact]
    public async Task DependencyInjection_AddKableGem_ResolvesAndLifecycleStartsCleanly()
    {
        var services = new ServiceCollection();
        services.AddKableGem(
            gem =>
            {
                gem.DeviceId = 12;
                gem.ModelName = "DI-GEM";
            },
            hsms =>
            {
                hsms.Host = "127.0.0.1";
                hsms.Port = 0;
                hsms.SessionId = 12;
            });

        await using ServiceProvider provider = services.BuildServiceProvider();
        IGemEngine engine = provider.GetRequiredService<IGemEngine>();
        Assert.Same(engine, provider.GetRequiredService<GemEngine>());

        await engine.StartAsync();
        Assert.Equal(GemCommState.WaitCrFromHost, engine.State.CommState);
        await engine.StopAsync();
        Assert.Equal(GemCommState.Disabled, engine.State.CommState);
    }

    private static void ConfigureSampleEventsAndAlarms(GemEngine engine)
    {
        engine.Variables.RegisterDvid(101, "Seq", SecsItemFormat.U4);
        engine.Events.RegisterEvent(new GemEventDefinition(1000, "SampleEvent"));
        engine.Events.DefineReports([new GemReportDefinition(10, [101])]);
        engine.Events.LinkEventReports([(1000, [10])]);
        engine.Alarms.RegisterAlarm(new GemAlarmDefinition(500, "TempHigh", Code: 1));
    }
}
