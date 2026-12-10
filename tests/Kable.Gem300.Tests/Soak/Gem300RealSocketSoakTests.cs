namespace Kable.Gem300.Tests.Soak;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Gem.Abstractions;
using Kable.Gem.Models;
using Kable.Gem.States;
using Kable.Gem300.E40;
using Kable.Gem300.E87;
using Kable.Gem300.E90;
using Kable.Gem300.E94;
using Kable.Gem300.Host;
using Kable.Gem300.Tests.Acceptance;
using Kable.Gem300.Tracking;
using Kable.Hsms.Secs2;
using Xunit;

public sealed class Gem300RealSocketSoakTests
{
    [Theory]
    [InlineData(10, 20, 4)]
    [InlineData(25, 22, 8)]
    public async Task MultiLotGem300Burst_WithForcedTcpDropsAndSqliteWalSpool_PreservesSequenceAndBoundedHeap(
        int lotCount,
        int soakEventsPerLot,
        int dropEveryLots)
    {
        await using RealTcpGem300Rig rig = await RealTcpGem300Rig.CreateAsync(maxSpoolCount: 4000);
        var tracker = new HostReceiptTracker();
        (Gem300HostSimulator host, AbortableTcpConnectionFactory tcpFactory) = rig.CreateHost();
        tracker.Attach(host);

        await RealTcpGem300Rig.EnsureHostOnlineWithSpoolingAsync(rig.Gem, host);

        uint nextSeq = 0;
        int expectedAlarms = 0;

        try
        {
            // Warmup lot establishes steady-state allocations before heap baseline
            nextSeq = await ExecuteLotAsync(rig, host, tracker, lotIndex: 0, soakEventsPerLot, nextSeq, forceDrop: false, tcpFactory);
            expectedAlarms += 2;
            await tracker.WaitForCountsAsync((int)nextSeq, expectedAlarms, TimeSpan.FromSeconds(10));

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long baselineHeapBytes = GC.GetTotalMemory(forceFullCollection: true);

            for (int lot = 1; lot <= lotCount; lot++)
            {
                bool forceDrop = lot % dropEveryLots == 0;
                uint seqAfterLot = await ExecuteLotAsync(rig, host, tracker, lot, soakEventsPerLot, nextSeq, forceDrop, tcpFactory);
                nextSeq = seqAfterLot;
                expectedAlarms += 2;

                if (forceDrop)
                {
                    await host.DisposeAsync();
                    (host, tcpFactory) = rig.CreateHost();
                    tracker.Attach(host);
                    await RealTcpGem300Rig.EnsureHostOnlineWithSpoolingAsync(rig.Gem, host);

                    byte rsda = await host.Gem.PurgeOrTransmitSpoolAsync(0);
                    rsda.Should().Be(0);
                    await tracker.WaitForCountsAsync((int)nextSeq, expectedAlarms, TimeSpan.FromSeconds(15));
                    await rig.Gem.Spooling.WaitForTransmitIdleAsync().WaitAsync(TimeSpan.FromSeconds(15));

                    GemSpoolStats statsAfterFlush = await rig.SpoolStore.GetStatsAsync();
                    statsAfterFlush.Count.Should().Be(0);
                    statsAfterFlush.TotalDropped.Should().Be(0);
                    rig.Gem.State.SpoolState.Should().Be(GemSpoolState.Inactive);
                }
            }

            await tracker.WaitForCountsAsync((int)nextSeq, expectedAlarms, TimeSpan.FromSeconds(15));
            (List<uint> receivedSeqs, List<bool> receivedAlarms) = tracker.Snapshot();

            receivedSeqs.Count.Should().Be((int)nextSeq);
            for (int i = 0; i < receivedSeqs.Count; i++)
            {
                receivedSeqs[i].Should().Be((uint)(i + 1));
            }

            receivedAlarms.Count.Should().Be(expectedAlarms);
            for (int i = 0; i < receivedAlarms.Count; i += 2)
            {
                receivedAlarms[i].Should().BeTrue();
                receivedAlarms[i + 1].Should().BeFalse();
            }

            GemSpoolStats finalStats = await rig.SpoolStore.GetStatsAsync();
            finalStats.Count.Should().Be(0);
            finalStats.TotalEnqueued.Should().BeGreaterThan(0);
            finalStats.TotalTransmitted.Should().Be(finalStats.TotalEnqueued);
            finalStats.TotalDropped.Should().Be(0);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long heapDelta = GC.GetTotalMemory(forceFullCollection: true) - baselineHeapBytes;
            heapDelta.Should().BeLessThan(32L * 1024L * 1024L);
        }
        finally
        {
            await host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }

        await rig.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static async Task<uint> ExecuteLotAsync(
        RealTcpGem300Rig rig,
        Gem300HostSimulator host,
        HostReceiptTracker tracker,
        int lotIndex,
        int soakEventsPerLot,
        uint nextSeq,
        bool forceDrop,
        AbortableTcpConnectionFactory tcpFactory)
    {
        IGem300Engine eq = rig.Equipment;
        string carrierId = $"CARR-SOAK-{lotIndex:D4}";
        string pjId = $"PJ-SOAK-{lotIndex:D4}";
        string cjId = $"CJ-SOAK-{lotIndex:D4}";
        string waferId = $"WAFER-SOAK-{lotIndex:D4}";
        string lotId = $"LOT-SOAK-{lotIndex:D4}";

        _ = await eq.E87.CarrierArrivedAsync(1, carrierId, [E87SlotState.CorrectlyOccupied, E87SlotState.Empty]);
        (await host.E40.CreateProcessJobAsync(new E40ProcessJobCreateRequest(
            DataId: (uint)(lotIndex + 1),
            ProcessJobId: pjId,
            MaterialFormat: E40MaterialFormat.Carriers,
            Materials: [new E40MaterialSpec(carrierId, [1])],
            Recipe: new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "ETCH-300", new Dictionary<string, SecsItem>(StringComparer.Ordinal)),
            ProcessStart: false,
            PauseEvents: []))).Succeeded.Should().BeTrue();

        (await host.E40.CreateControlJobAsync(new E94ControlJobCreateRequest(
            cjId, [carrierId], [pjId], E94StartMethod.HostStart, "DCP-300"))).Status.Succeeded.Should().BeTrue();
        (await host.E40.SendControlJobCommandAsync((uint)(lotIndex + 1), cjId, E94ControlJobCommand.Start)).Succeeded.Should().BeTrue();

        (await eq.E116.SetBusyAsync("ETCH-300", E116TaskType.Process)).Should().BeTrue();
        _ = await eq.E90.CreateSubstrateAsync(waferId, "LP1", lotId: lotId, sourceCarrierId: carrierId, sourceSlot: 1, destinationLocationId: "LP1");
        (await eq.E90.TransferSubstrateAsync(waferId, "Align1")).Should().BeTrue();
        (await eq.E90.TransferSubstrateAsync(waferId, "PM1")).Should().BeTrue();

        (await eq.E157.BeginSetupAsync("ETCH-300")).Should().BeTrue();
        (await eq.E157.MarkReadyAsync()).Should().BeTrue();
        (await eq.E157.StartProcessAsync()).Should().BeTrue();
        (await eq.E157.StartStepAsync(1, "STEP-1", "MainEtch")).Should().BeTrue();
        (await eq.E90.StartProcessingAsync(waferId, "ETCH-300")).Should().BeTrue();

        int halfEvents = soakEventsPerLot / 2;
        for (int i = 0; i < halfEvents; i++)
        {
            nextSeq++;
            var dvid = new Dictionary<GemId, SecsItem> { [RealTcpGem300Rig.SoakSeqDvid] = SecsItem.U4(nextSeq) };
            (await eq.Gem.TriggerEventAsync(RealTcpGem300Rig.SoakStepCeid, dvid)).Should().BeTrue();
        }

        if (forceDrop)
        {
            // Wait for pre-drop online events to reach the host before breaking the socket
            await tracker.WaitForCountsAsync((int)nextSeq, lotIndex * 2, TimeSpan.FromSeconds(10));
            tcpFactory.AbortActiveConnection("Forced mid-lot TCP drop");
            await Gem300AcceptancePair.WaitUntilAsync(() => !eq.Gem.State.IsCommunicating, TimeSpan.FromSeconds(5));
        }

        for (int i = halfEvents; i < soakEventsPerLot; i++)
        {
            nextSeq++;
            var dvid = new Dictionary<GemId, SecsItem> { [RealTcpGem300Rig.SoakSeqDvid] = SecsItem.U4(nextSeq) };
            (await eq.Gem.TriggerEventAsync(RealTcpGem300Rig.SoakStepCeid, dvid)).Should().BeTrue();
        }

        (await eq.Gem.SetAlarmAsync(RealTcpGem300Rig.ChamberAlarmId)).Should().BeTrue();
        (await eq.Gem.ClearAlarmAsync(RealTcpGem300Rig.ChamberAlarmId)).Should().BeTrue();

        (await eq.E157.CompleteStepAsync()).Should().BeTrue();
        (await eq.E157.CompleteProcessAsync()).Should().BeTrue();
        (await eq.E90.CompleteProcessingAsync(waferId, E90SubstrateProcessingState.Processed)).Should().BeTrue();
        (await eq.E90.TransferSubstrateAsync(waferId, "LP1")).Should().BeTrue();
        (await eq.E116.SetIdleAsync()).Should().BeTrue();
        (await eq.E40.CompleteProcessAsync(pjId)).Should().BeTrue();

        if (forceDrop)
        {
            eq.Gem.State.SpoolState.Should().Be(GemSpoolState.Active);
            File.Exists(rig.WalPath).Should().BeTrue();
            new FileInfo(rig.WalPath).Length.Should().BeGreaterThan(0);

            GemSpoolStats stats = await rig.SpoolStore.GetStatsAsync();
            stats.Count.Should().BeGreaterThanOrEqualTo(soakEventsPerLot - halfEvents + 2);
        }
        else
        {
            (await host.E87.CarrierReleaseAsync((uint)(lotIndex + 1), carrierId, 1)).Succeeded.Should().BeTrue();
            (await host.E40.DequeueProcessJobsAsync((uint)(lotIndex + 1), [pjId])).Succeeded.Should().BeTrue();
        }

        (await eq.E87.CarrierRemovedAsync(1)).Should().BeTrue();
        (await eq.E90.RemoveSubstrateAsync(waferId)).Should().BeTrue();
        _ = eq.E94.DeleteControlJob(cjId, out _);
        return nextSeq;
    }
}
