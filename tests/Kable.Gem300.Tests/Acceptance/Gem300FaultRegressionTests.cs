namespace Kable.Gem300.Tests.Acceptance;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Engine;
using Kable.Gem;
using Kable.Gem.Modeling;
using Kable.Gem.States;
using Kable.Gem.Transports;
using Kable.Gem300.E40;
using Kable.Gem300.Host;
using Kable.Hsms;
using Kable.Hsms.Codecs;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Kable.Testing.Faults;
using Xunit;

public sealed class Gem300FaultRegressionTests
{
    [Theory]
    [InlineData("dribble-1byte")]
    [InlineData("coalesce-2frames")]
    public async Task TransportFramingFaults_DribbleAndCoalesce_ExecuteGem300TransactionsCleanly(string mode)
    {
        GemModelDocument doc = await Gem300AcceptancePair.LoadFabModelAsync();
        IFaultPlan[] plans = mode == "dribble-1byte"
            ? [new DribbleFaultPlan(chunkSize: 1, yieldBetweenChunks: false)]
            : [new CoalesceFaultPlan(frameCount: 2, targetDirection: FaultDirection.Inbound)];

        await using var faultContext = new FaultInjectionConnectionContext(plans);
        await using var listener = new FaultServerListener();
        listener.EnqueuePeer(faultContext);

        var serverHsms = new HsmsOptions
        {
            SessionId = 10,
            T3ReplyTimeout = mode == "coalesce-2frames" ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(10)
        };
        var clientHsms = new HsmsOptions
        {
            SessionId = 10,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(10)
        };

        GemOptions gemOptions = doc.ToGemOptions();
        if (mode == "coalesce-2frames")
        {
            gemOptions.EstablishCommDelay = TimeSpan.FromMilliseconds(50);
        }

        await using var server = new HsmsServer(listener, serverHsms);
        await using var transport = new HsmsServerGemTransport(server, deviceId: 10, ownsServer: false);
        await using var gem = new GemEngine(transport, gemOptions, ownsTransport: false);
        await using var eq = new Gem300Engine(gem);
        _ = eq.ApplyModel(doc);
        await eq.StartAsync();

        var session = new KableSession<HsmsMessage>(
            new FaultInjectionConnectionFactory(faultContext),
            new HsmsCodec(t8NetworkIntercharacterTimeout: TimeSpan.FromSeconds(10)));
        await using var host = new Gem300HostSimulator(new HsmsClient(session, clientHsms), ownsClient: true);

        await Gem300AcceptancePair.ConnectAndWaitAsync(eq.Gem, host.Gem);

        if (mode == "coalesce-2frames")
        {
            Task<Gem300HostObjectTypesResult> t1 = host.E39.GetObjectTypesAsync();
            await Task.Delay(30);
            Task<uint> t2 = host.E40.GetRemainingSpaceAsync();
            await Task.WhenAll(t1, t2);
            (await t1).Status.Succeeded.Should().BeTrue();
            (await t2).Should().BeGreaterThan(0);
            ((CoalesceFaultPlan)plans[0]).CoalescedFlushes.Should().BeGreaterThanOrEqualTo(1);
        }
        else
        {
            var types = await host.E39.GetObjectTypesAsync();
            types.Status.Succeeded.Should().BeTrue();
            var pj = await host.E40.CreateProcessJobAsync(new E40ProcessJobCreateRequest(
                1,
                "PJ-DRIBBLE",
                E40MaterialFormat.Carriers,
                [new E40MaterialSpec("CARR-D1", [1])],
                new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "RCP-D1", new Dictionary<string, SecsItem>(StringComparer.Ordinal)),
                ProcessStart: false,
                PauseEvents: []));
            pj.Succeeded.Should().BeTrue();
            DribbleFaultPlan dribble = (DribbleFaultPlan)plans[0];
            dribble.InboundChunksEmitted.Should().BeGreaterThan(20);
            dribble.OutboundChunksEmitted.Should().BeGreaterThan(20);
        }
    }

    [Fact]
    public async Task HalfOpenReset_DuringActiveLot_SpoolsS5AndS6ToSqliteWal_AndFlushesOnReconnect()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "kable-gem300-spool", Guid.NewGuid().ToString("N"));
        string dbPath = Path.Combine(tempDir, "gem300_spool.db");

        try
        {
            GemModelDocument doc = await Gem300AcceptancePair.LoadFabModelAsync();
            var resetPlan = HalfOpenBlackholeFaultPlan.TcpResetAfterBytes(256, FaultDirection.Outbound);
            await using var faultContext1 = new FaultInjectionConnectionContext(resetPlan);
            await using var faultContext2 = new FaultInjectionConnectionContext();
            await using var listener = new FaultServerListener();
            listener.EnqueuePeer(faultContext1);

            var hsmsOptions = new HsmsOptions
            {
                SessionId = 10,
                T3ReplyTimeout = TimeSpan.FromSeconds(5),
                T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
                T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(10)
            };

            await using var server = new HsmsServer(listener, hsmsOptions);
            await using var transport = new HsmsServerGemTransport(server, deviceId: 10, ownsServer: false);
            GemOptions gemOptions = doc.ToGemOptions();
            gemOptions.SpoolDatabasePath = dbPath;
            gemOptions.MaxSpoolCount = 100;

            await using var gem = new GemEngine(transport, gemOptions, ownsTransport: false);
            await using var eq = new Gem300Engine(gem);
            _ = eq.ApplyModel(doc);
            await eq.StartAsync();

            var session1 = new KableSession<HsmsMessage>(
                new FaultInjectionConnectionFactory(faultContext1),
                new HsmsCodec(t8NetworkIntercharacterTimeout: TimeSpan.FromSeconds(10)));
            await using (var host1 = new Gem300HostSimulator(new HsmsClient(session1, hsmsOptions), ownsClient: true))
            {
                await Gem300AcceptancePair.ConnectAndWaitAsync(eq.Gem, host1.Gem);
                (await host1.Gem.ConfigureSpoolingAsync([(6, [11]), (5, [1])])).Accepted.Should().BeTrue();
                eq.Gem.State.ControlState.Should().Be(GemControlState.OnlineRemote);

                var pjCreate = await host1.E40.CreateProcessJobAsync(new E40ProcessJobCreateRequest(
                    1,
                    "PJ-SPOOL",
                    E40MaterialFormat.Carriers,
                    [new E40MaterialSpec("CARR-SP", [1])],
                    new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "RCP-SP", new Dictionary<string, SecsItem>(StringComparer.Ordinal)),
                    ProcessStart: true,
                    PauseEvents: []));
                pjCreate.Succeeded.Should().BeTrue();

                await Assert.ThrowsAnyAsync<Exception>(() => host1.Gem.DownloadRecipeAsync("BIG-RCP", new byte[512]));
                await Gem300AcceptancePair.WaitUntilAsync(() => !eq.Gem.State.IsCommunicating);
                resetPlan.ResetInjected.Should().BeTrue();
            }

            (await eq.E40.CompleteProcessAsync("PJ-SPOOL")).Should().BeTrue();
            (await eq.Gem.SetAlarmAsync(9001)).Should().BeTrue();
            (await eq.Gem.ClearAlarmAsync(9001)).Should().BeTrue();
            eq.Gem.State.SpoolState.Should().Be(GemSpoolState.Active);

            listener.EnqueuePeer(faultContext2);
            var session2 = new KableSession<HsmsMessage>(
                new FaultInjectionConnectionFactory(faultContext2),
                new HsmsCodec(t8NetworkIntercharacterTimeout: TimeSpan.FromSeconds(10)));
            await using var host2 = new Gem300HostSimulator(new HsmsClient(session2, hsmsOptions), ownsClient: true);

            var flushedOrder = new List<string>();
            var flushDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host2.Gem.EventReportReceived += (_, e) =>
            {
                lock (flushedOrder)
                {
                    flushedOrder.Add($"S6F11:{e.Ceid.NumericValue}");
                    if (flushedOrder.Count >= 3) flushDone.TrySetResult();
                }
            };
            host2.Gem.AlarmReportReceived += (_, a) =>
            {
                lock (flushedOrder)
                {
                    flushedOrder.Add($"S5F1:{a.AlarmId.NumericValue}:{(a.IsSet ? "SET" : "CLR")}");
                    if (flushedOrder.Count >= 3) flushDone.TrySetResult();
                }
            };

            await Gem300AcceptancePair.ConnectAndWaitAsync(eq.Gem, host2.Gem);
            (await host2.Gem.PurgeOrTransmitSpoolAsync(0)).Should().Be(0);
            await flushDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await gem.Spooling.WaitForTransmitIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

            flushedOrder.Should().Equal(["S6F11:5205", "S5F1:9001:SET", "S5F1:9001:CLR"]);
            eq.Gem.State.SpoolState.Should().Be(GemSpoolState.Inactive);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { }
            }
        }
    }
}
