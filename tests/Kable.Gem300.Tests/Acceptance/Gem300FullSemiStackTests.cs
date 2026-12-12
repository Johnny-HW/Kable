namespace Kable.Gem300.Tests.Acceptance;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Gem.Host;
using Kable.Gem.States;
using Kable.Gem.Trace;
using Kable.Gem300.E142;
using Kable.Gem300.E40;
using Kable.Gem300.E84;
using Kable.Gem300.E87;
using Kable.Gem300.E90;
using Kable.Gem300.E94;
using Kable.Gem300.Host;
using Kable.Gem300.Tracking;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class Gem300FullSemiStackTests
{
    [Theory]
    [InlineData(E94StartMethod.HostStart, false)]
    [InlineData(E94StartMethod.AutoStart, true)]
    public async Task FullSemi300mmStack_E84Load_E87S3F27_E94E40_E142E90_FdcTrace_E84Unload_Succeeds(
        E94StartMethod startMethod,
        bool bypassVerification)
    {
        var fakeClock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
        await using var pair = await Gem300AcceptancePair.CreateAsync(
            configureGem300: opts =>
            {
                opts.E87.BypassCarrierIdVerification = bypassVerification;
                opts.E87.BypassSlotMapVerification = bypassVerification;
                opts.E87.AutoProceedOnIdVerified = false;
            },
            configureGem: gem => gem.TimeProvider = fakeClock);

        IGem300Engine eq = pair.Equipment;
        Gem300HostSimulator host = pair.Host;

        var comm = await host.Gem.EstablishCommAsync();
        comm.Accepted.Should().BeTrue();
        (await host.Gem.RequestOfflineAsync()).Should().Be(0);
        (await host.Gem.RequestOnlineAsync()).Should().Be(0);
        eq.Gem.State.ControlState.Should().Be(GemControlState.OnlineRemote);

        // 1. E84 PIO Load via E84HandshakeController + E84LoadPortBridge
        eq.E87.TryGetLoadPort(1, out E87LoadPortStateMachine? lp1).Should().BeTrue();
        var port = new InMemoryE84SignalPort();
        await using var e84 = new E84HandshakeController(port, new E84Options { TimeProvider = fakeClock });
        using var e84Bridge = new E84LoadPortBridge(e84, lp1!);
        await e84Bridge.InitializeAsync();
        port.PassiveSignals.HasFlag(E84PassiveSignals.HoAvbl).Should().BeTrue();

        await RunE84TransferAsync(port, e84, isLoad: true);
        lp1!.TransferState.Should().Be(E87TransferState.TransferBlocked);
        port.PassiveSignals.HasFlag(E84PassiveSignals.HoAvbl).Should().BeFalse();

        // 2. E87 S3F27 ChangeAccess (Manual -> Auto) + Carrier Arrival & Verification
        (await host.E87.ChangeAccessS3F27Async(E87AccessMode.Manual, [1])).Succeeded.Should().BeTrue();
        lp1.AccessMode.Should().Be(E87AccessMode.Manual);
        (await host.E87.ChangeAccessS3F27Async(E87AccessMode.Auto, [1])).Succeeded.Should().BeTrue();
        lp1.AccessMode.Should().Be(E87AccessMode.Auto);

        E87CarrierStateMachine carrier = await eq.E87.CarrierArrivedAsync(
            portId: 1,
            carrierId: "CARR-STACK-01",
            initialSlotMap: [E87SlotState.CorrectlyOccupied, E87SlotState.Empty]);
        await VerifyCarrierAsync(host, carrier, bypassVerification);

        // 3. E40 PRJobCreateEnh (S16F11) + E94 ControlJob (S14F9 / S16F27)
        (await host.E40.CreateProcessJobAsync(new E40ProcessJobCreateRequest(
            DataId: 10,
            ProcessJobId: "PJ-STACK-01",
            MaterialFormat: E40MaterialFormat.Carriers,
            Materials: [new E40MaterialSpec("CARR-STACK-01", [1])],
            Recipe: new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "ETCH-STACK", new Dictionary<string, SecsItem>(StringComparer.Ordinal)),
            ProcessStart: false,
            PauseEvents: []))).Succeeded.Should().BeTrue();

        (await host.E40.CreateControlJobAsync(new E94ControlJobCreateRequest(
            ControlJobId: "CJ-STACK-01",
            CarrierInputSpec: ["CARR-STACK-01"],
            ProcessJobIds: ["PJ-STACK-01"],
            StartMethod: startMethod,
            DataCollectionPlan: "DCP-STACK"))).Status.Succeeded.Should().BeTrue();

        eq.E94.TryGetControlJob("CJ-STACK-01", out E94ControlJob? cj).Should().BeTrue();
        eq.E40.TryGetJob("PJ-STACK-01", out E40ProcessJob? pj).Should().BeTrue();
        if (startMethod == E94StartMethod.HostStart)
        {
            (await host.E40.SendControlJobCommandAsync(11, "CJ-STACK-01", E94ControlJobCommand.Start)).Succeeded.Should().BeTrue();
        }
        else
        {
            await Gem300AcceptancePair.WaitUntilAsync(() => cj!.State == E94ControlJobState.Executing && pj!.State == E40ProcessJobState.Processing);
        }

        // 4. E142 WaferMap XML round-trip + E142E90Bridge -> E90/E39/E116/E157 execution
        E142MapData parsedMap = E142XmlSerializer.Deserialize(E142XmlSerializer.Serialize(BuildWaferMap("WAFER-STACK-01")));
        var e142Bridge = new E142E90Bridge(eq.E90, eq.E39);
        E90Substrate wafer = await e142Bridge.ProjectOrCreateAsync(
            parsedMap,
            "WAFER-STACK-01",
            "LP1",
            sourceCarrierId: "CARR-STACK-01",
            sourceSlot: 1);

        var e39Attrs = await host.E39.GetAttributesAsync(
            objectType: "Substrate",
            objectIds: ["WAFER-STACK-01"],
            attributeNames: ["MapLayoutId", "MapPassDies", "MapFailDies"]);
        e39Attrs.Status.Succeeded.Should().BeTrue();
        e39Attrs.Objects[0].Attributes["MapPassDies"].GetU4().Should().Be(3u);
        e39Attrs.Objects[0].Attributes["MapFailDies"].GetU4().Should().Be(1u);

        (await eq.E116.SetBusyAsync("ETCH-STACK", E116TaskType.Process)).Should().BeTrue();
        (await eq.E90.TransferSubstrateAsync("WAFER-STACK-01", "Align1")).Should().BeTrue();
        (await eq.E90.TransferSubstrateAsync("WAFER-STACK-01", "PM1")).Should().BeTrue();
        (await eq.E157.BeginSetupAsync("ETCH-STACK")).Should().BeTrue();
        (await eq.E157.MarkReadyAsync()).Should().BeTrue();
        (await eq.E157.StartProcessAsync()).Should().BeTrue();
        (await eq.E157.StartStepAsync(1, "STEP-1", "MainEtch")).Should().BeTrue();
        (await eq.E90.StartProcessingAsync("WAFER-STACK-01", "ETCH-STACK")).Should().BeTrue();

        // 5. FDC Trace (S2F23 / S6F1) sampling live E90/E157 SVIDs during processing
        var traceSamples = new ConcurrentQueue<GemHostTraceData>();
        host.Gem.TraceDataReceived += (_, trace) => traceSamples.Enqueue(trace);
        (await host.Gem.InitializeTraceS2F23Async(1, "000001", 3, 1, [3401, 3604])).Should().Be(GemTraceAck.Ok);

        for (int sample = 1; sample <= 3; sample++)
        {
            fakeClock.Advance(TimeSpan.FromSeconds(1));
            int expectedCount = sample;
            await Gem300AcceptancePair.WaitUntilAsync(() => traceSamples.Count >= expectedCount);
        }

        traceSamples.Count.Should().Be(3);
        eq.Gem.Trace.ActiveTraceCount.Should().Be(0);
        traceSamples.TryPeek(out GemHostTraceData? firstSample).Should().BeTrue();
        firstSample!.Values[1].GetU4().Should().Be(1u);

        // 6. Complete processing -> S3F17 CarrierRelease -> E84 PIO Unload
        (await eq.E157.CompleteStepAsync()).Should().BeTrue();
        (await eq.E157.CompleteProcessAsync()).Should().BeTrue();
        (await eq.E90.CompleteProcessingAsync("WAFER-STACK-01", E90SubstrateProcessingState.Processed)).Should().BeTrue();
        (await eq.E90.TransferSubstrateAsync("WAFER-STACK-01", "LP1")).Should().BeTrue();
        wafer.TransportState.Should().Be(E90SubstrateTransportState.AtSource);
        (await eq.E116.SetIdleAsync()).Should().BeTrue();

        (await eq.E40.CompleteProcessAsync("PJ-STACK-01")).Should().BeTrue();
        pj!.State.Should().Be(E40ProcessJobState.Complete);
        cj!.State.Should().Be(E94ControlJobState.Completed);

        (await host.E87.CarrierReleaseAsync(20, "CARR-STACK-01", 1)).Succeeded.Should().BeTrue();
        lp1.TransferState.Should().Be(E87TransferState.ReadyToUnload);
        port.PassiveSignals.HasFlag(E84PassiveSignals.HoAvbl).Should().BeTrue();

        await RunE84TransferAsync(port, e84, isLoad: false);
        lp1.TransferState.Should().Be(E87TransferState.ReadyToLoad);
        lp1.AssociationState.Should().Be(E87AssociationState.NotAssociated);
        e84.IsCarrierPresent.Should().BeFalse();
        port.PassiveSignals.HasFlag(E84PassiveSignals.HoAvbl).Should().BeTrue();
    }

    private static async Task RunE84TransferAsync(InMemoryE84SignalPort port, E84HandshakeController e84, bool isLoad)
    {
        port.SetActiveSignals(E84ActiveSignals.Valid | E84ActiveSignals.Cs0);
        E84PassiveSignals expectedReq = isLoad ? E84PassiveSignals.LReq : E84PassiveSignals.UReq;
        port.PassiveSignals.HasFlag(expectedReq).Should().BeTrue();

        port.SetActiveBit(E84ActiveSignals.TrReq, true);
        port.PassiveSignals.HasFlag(E84PassiveSignals.Ready).Should().BeTrue();

        port.SetActiveBit(E84ActiveSignals.Busy, true);
        await e84.SetCarrierPresentAsync(isLoad);
        port.SetActiveSignals(E84ActiveSignals.Valid | E84ActiveSignals.Cs0 | E84ActiveSignals.Compt);
        port.SetActiveSignals(E84ActiveSignals.None);
    }

    private static async Task VerifyCarrierAsync(Gem300HostSimulator host, E87CarrierStateMachine carrier, bool bypassVerification)
    {
        if (bypassVerification)
        {
            carrier.IdStatus.Should().Be(E87CarrierIdStatus.IdVerificationOk);
            carrier.SlotMapStatus.Should().Be(E87SlotMapStatus.SlotMapVerificationOk);
            return;
        }

        (await host.E87.ProceedWithCarrierAsync(1, carrier.CarrierId, 1)).Succeeded.Should().BeTrue();
        (await host.E87.ProceedWithCarrierAsync(
            2,
            carrier.CarrierId,
            1,
            new Dictionary<string, SecsItem>(StringComparer.Ordinal)
            {
                ["SLOTMAP"] = SecsItem.L(SecsItem.U1((byte)E87SlotState.CorrectlyOccupied), SecsItem.U1((byte)E87SlotState.Empty))
            })).Succeeded.Should().BeTrue();

        carrier.IdStatus.Should().Be(E87CarrierIdStatus.IdVerificationOk);
        carrier.SlotMapStatus.Should().Be(E87SlotMapStatus.SlotMapVerificationOk);
    }

    private static E142MapData BuildWaferMap(string substrateId) => new(
        [new E142Layout("WAFER-2x3", 3, 2)],
        [new E142Substrate(substrateId, "Wafer", "LOT-STACK", SlotNumber: 1)],
        [
            new E142SubstrateMap(
                substrateId,
                "WAFER-2x3",
                E142OriginLocation.LowerLeft,
                E142Orientation.Deg90,
                [
                    new E142Overlay(
                        "WaferSort",
                        E142BinCodeFormat.Ascii,
                        ".",
                        [[".", "1", "1"], ["1", "2", "."]],
                        [
                            new E142BinDefinition("1", BinQuality: "Pass"),
                            new E142BinDefinition("2", BinQuality: "Fail")
                        ])
                ])
        ]);
}
