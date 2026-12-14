namespace Kable.Gem300.Tests.Acceptance;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Common.Testing.Traits;
using System.Linq;
using Shouldly;
using Kable.Gem.Models;
using Kable.Gem.States;
using Kable.Gem300.E39;
using Kable.Gem300.E40;
using Kable.Gem300.E87;
using Kable.Gem300.E90;
using Kable.Gem300.E94;
using Kable.Gem300.Host;
using Kable.Gem300.Tracking;
using Kable.Hsms.Secs2;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class Gem300FabComplianceTests
{
    [Theory]
    [InlineData(E94StartMethod.AutoStart, false)]
    [InlineData(E94StartMethod.HostStart, false)]
    [InlineData(E94StartMethod.AutoStart, true)]
    [InlineData(E94StartMethod.HostStart, true)]
    public async Task Fab300mm_YamlDriven_EndToEndComplianceScenario_Succeeds(
        E94StartMethod startMethod,
        bool bypassVerification)
    {
        await using var pair = await Gem300AcceptancePair.CreateAsync(opts =>
        {
            opts.E87.BypassCarrierIdVerification = bypassVerification;
            opts.E87.BypassSlotMapVerification = bypassVerification;
            opts.E87.AutoProceedOnIdVerified = false;
        });

        IGem300Engine eq = pair.Equipment;
        Gem300HostSimulator host = pair.Host;

        eq.Gem.Options.ModelName.ShouldBe("FAB300-CLUSTER-01");
        eq.E87.TryGetLoadPort(1, out E87LoadPortStateMachine? lp1).ShouldBeTrue();
        lp1!.PortName.ShouldBe("LP1");
        eq.E90.TryGetLocation("PM1", out _).ShouldBeTrue();
        eq.ObjectStore.TryGetObjectType("ChamberSlot", out _).ShouldBeTrue();

        var receivedCeids = new ConcurrentQueue<uint>();
        host.Gem.EventReportReceived += (_, e) => receivedCeids.Enqueue(e.Ceid.NumericValue);

        // 1. S1F13/14 + S1F15/16 -> S1F17/18 -> OnlineRemote
        var comm = await host.Gem.EstablishCommAsync();
        comm.Accepted.ShouldBeTrue();
        comm.ModelName.ShouldBe("FAB300-CLUSTER-01");
        (await host.Gem.RequestOfflineAsync()).ShouldBe((byte)0);
        (await host.Gem.RequestOnlineAsync()).ShouldBe((byte)0);
        eq.Gem.State.ControlState.ShouldBe(GemControlState.OnlineRemote);

        // 2. Carrier Arrival + RFID & SlotMap Verify (or Bypass)
        E87CarrierStateMachine carrier = await eq.E87.CarrierArrivedAsync(
            portId: 1,
            carrierId: "CARR-300-01",
            initialSlotMap: [E87SlotState.CorrectlyOccupied, E87SlotState.Empty]);

        if (bypassVerification)
        {
            carrier.IdStatus.ShouldBe(E87CarrierIdStatus.IdVerificationOk);
            carrier.SlotMapStatus.ShouldBe(E87SlotMapStatus.SlotMapVerificationOk);
        }
        else
        {
            carrier.IdStatus.ShouldBe(E87CarrierIdStatus.WaitingForHost);
            carrier.SlotMapStatus.ShouldBe(E87SlotMapStatus.WaitingForHost);

            var idProceed = await host.E87.ProceedWithCarrierAsync(1, "CARR-300-01", 1);
            idProceed.Succeeded.ShouldBeTrue();
            carrier.IdStatus.ShouldBe(E87CarrierIdStatus.IdVerificationOk);

            var slotProceed = await host.E87.ProceedWithCarrierAsync(
                2,
                "CARR-300-01",
                1,
                new Dictionary<string, SecsItem>(StringComparer.Ordinal)
                {
                    ["SLOTMAP"] = SecsItem.L(SecsItem.U1((byte)E87SlotState.CorrectlyOccupied), SecsItem.U1((byte)E87SlotState.Empty))
                });
            slotProceed.Succeeded.ShouldBeTrue();
            carrier.SlotMapStatus.ShouldBe(E87SlotMapStatus.SlotMapVerificationOk);
        }

        // 3. E39 Object Services inspection (S14F5/7/1/3)
        var types = await host.E39.GetObjectTypesAsync();
        types.Status.Succeeded.ShouldBeTrue();
        foreach (var expectedType in new[] { "Carrier", "LoadPort", "ControlJob", "ChamberSlot" })
        {
            types.ObjectTypes.ShouldContain(expectedType);
        }

        var attrNames = await host.E39.GetAttributeNamesAsync(objectTypes: ["Carrier"]);
        attrNames.Status.Succeeded.ShouldBeTrue();
        attrNames.Types.Where(t => t.ObjectType == "Carrier").ShouldHaveSingleItem();

        var carrierAttrs = await host.E39.GetAttributesAsync(objectType: "Carrier", objectIds: ["CARR-300-01"]);
        carrierAttrs.Status.Succeeded.ShouldBeTrue();
        carrierAttrs.Objects.Where(o => o.ObjectId == "CARR-300-01").ShouldHaveSingleItem();

        // 4. E40 PRJobCreateEnh (S16F11/12) + S16F19/21 queries
        uint spaceBefore = await host.E40.GetRemainingSpaceAsync();
        var pjCreate = await host.E40.CreateProcessJobAsync(new E40ProcessJobCreateRequest(
            DataId: 10,
            ProcessJobId: "PJ-300-01",
            MaterialFormat: E40MaterialFormat.Carriers,
            Materials: [new E40MaterialSpec("CARR-300-01", [1])],
            Recipe: new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "ETCH-300", new Dictionary<string, SecsItem>(StringComparer.Ordinal)),
            ProcessStart: false,
            PauseEvents: []));
        pjCreate.Succeeded.ShouldBeTrue();

        var allJobs = await host.E40.GetAllProcessJobsAsync();
        allJobs.Where(j => j.ProcessJobId == "PJ-300-01" && j.State == E40ProcessJobState.Queued).ShouldHaveSingleItem();
        (await host.E40.GetRemainingSpaceAsync()).ShouldBe(spaceBefore - 1);

        // 5. E94 ControlJob Creation (S14F9) -> AutoStart or HostStart (S16F27)
        var cjCreate = await host.E40.CreateControlJobAsync(new E94ControlJobCreateRequest(
            ControlJobId: "CJ-300-01",
            CarrierInputSpec: ["CARR-300-01"],
            ProcessJobIds: ["PJ-300-01"],
            StartMethod: startMethod,
            DataCollectionPlan: "DCP-300"));
        cjCreate.Status.Succeeded.ShouldBeTrue();

        eq.E94.TryGetControlJob("CJ-300-01", out E94ControlJob? cj).ShouldBeTrue();
        eq.E40.TryGetJob("PJ-300-01", out E40ProcessJob? pj).ShouldBeTrue();

        if (startMethod == E94StartMethod.HostStart)
        {
            cj!.State.ShouldBe(E94ControlJobState.WaitingForStart);
            pj!.State.ShouldBe(E40ProcessJobState.Queued);

            var startReply = await host.E40.SendControlJobCommandAsync(11, "CJ-300-01", E94ControlJobCommand.Start);
            startReply.Succeeded.ShouldBeTrue();
        }
        else
        {
            await Gem300AcceptancePair.WaitUntilAsync(
                () => cj!.State == E94ControlJobState.Executing && pj!.State == E40ProcessJobState.Processing);
        }

        cj!.State.ShouldBe(E94ControlJobState.Executing);
        pj!.State.ShouldBe(E40ProcessJobState.Processing);
        carrier.AccessingStatus.ShouldBe(E87AccessingStatus.InAccess);

        // 6. E90 Wafer Movement + E116 EPT + E157 MPT Tracking
        (await eq.E116.SetBusyAsync("ETCH-300", E116TaskType.Process)).ShouldBeTrue();
        E90Substrate wafer = await eq.E90.CreateSubstrateAsync(
            "WAFER-300-01",
            "LP1",
            lotId: "LOT-300",
            sourceCarrierId: "CARR-300-01",
            sourceSlot: 1,
            destinationLocationId: "LP1");

        (await eq.E90.TransferSubstrateAsync("WAFER-300-01", "Align1")).ShouldBeTrue();
        (await eq.E90.TransferSubstrateAsync("WAFER-300-01", "PM1")).ShouldBeTrue();

        (await eq.E157.BeginSetupAsync("ETCH-300")).ShouldBeTrue();
        (await eq.E157.MarkReadyAsync()).ShouldBeTrue();
        (await eq.E157.StartProcessAsync()).ShouldBeTrue();
        (await eq.E157.StartStepAsync(1, "STEP-1", "MainEtch")).ShouldBeTrue();
        (await eq.E90.StartProcessingAsync("WAFER-300-01", "ETCH-300")).ShouldBeTrue();

        (await eq.E157.CompleteStepAsync()).ShouldBeTrue();
        (await eq.E157.CompleteProcessAsync()).ShouldBeTrue();
        (await eq.E90.CompleteProcessingAsync("WAFER-300-01", E90SubstrateProcessingState.Processed)).ShouldBeTrue();
        (await eq.E90.TransferSubstrateAsync("WAFER-300-01", "LP1")).ShouldBeTrue();
        wafer.TransportState.ShouldBe(E90SubstrateTransportState.AtSource);
        (await eq.E116.SetIdleAsync()).ShouldBeTrue();

        // 7. Complete PJ -> CJ AutoComplete -> S3F17 CarrierRelease -> CarrierRemoved
        (await eq.E40.CompleteProcessAsync("PJ-300-01")).ShouldBeTrue();
        pj.State.ShouldBe(E40ProcessJobState.Complete);
        cj.State.ShouldBe(E94ControlJobState.Completed);
        carrier.AccessingStatus.ShouldBe(E87AccessingStatus.CarrierComplete);

        var release = await host.E87.CarrierReleaseAsync(20, "CARR-300-01", 1);
        release.Succeeded.ShouldBeTrue();
        lp1.TransferState.ShouldBe(E87TransferState.ReadyToUnload);
        (await eq.E87.CarrierRemovedAsync(1)).ShouldBeTrue();
        lp1.TransferState.ShouldBe(E87TransferState.ReadyToLoad);

        // Verify YAML-bound S6F11 CEIDs arrived at the Host across all domains
        await Gem300AcceptancePair.WaitUntilAsync(() =>
        {
            var set = new HashSet<uint>(receivedCeids);
            return set.Contains(5101) && set.Contains(5205) && set.Contains(5306) &&
                   set.Contains(5404) && set.Contains(5501) && set.Contains(5604);
        });
    }
}
