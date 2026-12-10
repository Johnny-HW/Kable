namespace Kable.SoakRunner;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem;
using Kable.Gem.Abstractions;
using Kable.Gem.Models;
using Kable.Gem.Spooling;
using Kable.Gem300;
using Kable.Gem300.E40;
using Kable.Gem300.E87;
using Kable.Gem300.E90;
using Kable.Gem300.E94;
using Kable.Gem300.Host;
using Kable.Gem300.Tracking;
using Kable.Hsms.Secs2;

internal static class Gem300LotWorkload
{
    public static async Task RunSingleLotAsync(
        Gem300Engine eq,
        Gem300HostSimulator host,
        uint lotIndex,
        bool injectSpoolCycle,
        SqliteGemSpoolStore spoolStore,
        SoakTelemetry telemetry,
        CancellationToken ct)
    {
        string carrierId = $"CARR-{lotIndex:D6}";
        string pjId = $"PJ-{lotIndex:D6}";
        string cjId = $"CJ-{lotIndex:D6}";
        string waferId = $"WAF-{lotIndex:D6}";

        _ = await eq.E87.CarrierArrivedAsync(1, carrierId, [E87SlotState.CorrectlyOccupied, E87SlotState.Empty], ct);
        telemetry.AddTx(2);

        _ = await host.E40.CreateProcessJobAsync(new E40ProcessJobCreateRequest(
            lotIndex, pjId, E40MaterialFormat.Carriers, [new E40MaterialSpec(carrierId, [1])],
            new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "ETCH-300", new Dictionary<string, SecsItem>(StringComparer.Ordinal)),
            false, []), ct);
        _ = await host.E40.CreateControlJobAsync(new E94ControlJobCreateRequest(
            cjId, [carrierId], [pjId], E94StartMethod.AutoStart, "DCP-300"), ct);
        telemetry.AddTx(2);
        telemetry.AddRx(2);

        _ = await eq.E116.SetBusyAsync("ETCH-300", E116TaskType.Process, ct);
        _ = await eq.E90.CreateSubstrateAsync(waferId, "LP1", $"LOT-{lotIndex:D6}", carrierId, 1, "LP1", ct);
        _ = await eq.E90.TransferSubstrateAsync(waferId, "PM1", ct: ct);
        _ = await eq.E157.BeginSetupAsync("ETCH-300", ct);
        _ = await eq.E157.MarkReadyAsync(ct);
        _ = await eq.E157.StartProcessAsync(ct: ct);
        _ = await eq.E157.StartStepAsync(1, "STEP-1", "Etch", ct: ct);
        _ = await eq.E90.StartProcessingAsync(waferId, "ETCH-300", ct);
        telemetry.AddTx(5);

        if (injectSpoolCycle)
        {
            await host.DisconnectAsync(ct);
            while (eq.Gem.State.IsCommunicating && !ct.IsCancellationRequested)
            {
                await Task.Delay(10, ct);
            }
        }

        for (int s = 0; s < 4; s++)
        {
            var dvid = new Dictionary<GemId, SecsItem> { [Gem300ModelFactory.SoakSeqDvid] = SecsItem.U4((lotIndex * 10u) + (uint)s) };
            _ = await eq.Gem.TriggerEventAsync(Gem300ModelFactory.SoakStepCeid, dvid, ct);
            telemetry.AddTx();
        }

        _ = await eq.E157.CompleteStepAsync(ct: ct);
        _ = await eq.E157.CompleteProcessAsync(ct);
        _ = await eq.E90.CompleteProcessingAsync(waferId, E90SubstrateProcessingState.Processed, ct);
        _ = await eq.E90.TransferSubstrateAsync(waferId, "LP1", ct: ct);
        _ = await eq.E116.SetIdleAsync(ct);
        _ = await eq.E40.CompleteProcessAsync(pjId, ct);
        telemetry.AddTx(5);

        if (!injectSpoolCycle)
        {
            _ = await host.E87.CarrierReleaseAsync(lotIndex, carrierId, 1, ct);
            _ = await host.E40.DequeueProcessJobsAsync(lotIndex, [pjId], ct);
            telemetry.AddTx(2);
            telemetry.AddRx(2);
        }

        _ = await eq.E87.CarrierRemovedAsync(1, ct);
        _ = await eq.E90.RemoveSubstrateAsync(waferId, ct);
        _ = eq.E94.DeleteControlJob(cjId, out _);
        telemetry.AddTx(2);

        if (injectSpoolCycle)
        {
            GemSpoolStats stats = await spoolStore.GetStatsAsync(ct);
            telemetry.SetActiveSpoolCount(stats.Count);
        }
    }
}
