namespace Kable.Gem300.Tests.E90;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Gem;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Gem300.E39;
using Kable.Gem300.E90;
using Kable.Gem300.Tests.TestHelpers;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class E90SubstrateManagerTests
{
    private static void BindE90Roles(GemEngine engine)
    {
        var ceids = new Dictionary<string, uint>
        {
            [GemSemanticRoles.E90.SubstrateCreated] = 6001,
            [GemSemanticRoles.E90.SubstrateLocationChanged] = 6002,
            [GemSemanticRoles.E90.SubstrateProcessingStarted] = 6003,
            [GemSemanticRoles.E90.SubstrateProcessingCompleted] = 6004,
            [GemSemanticRoles.E90.SubstrateRemoved] = 6005
        };

        foreach (KeyValuePair<string, uint> kvp in ceids)
        {
            engine.Roles.Bind(kvp.Key, kvp.Value);
            engine.Events.RegisterEvent(new GemEventDefinition(kvp.Value, kvp.Key, EnabledByDefault: true));
        }

        var vids = new Dictionary<string, uint>
        {
            [GemSemanticRoles.E90.SubstrateId] = 6101,
            [GemSemanticRoles.E90.SubstrateLocation] = 6102,
            [GemSemanticRoles.E90.SubstrateState] = 6103,
            [GemSemanticRoles.E90.LotId] = 6104
        };

        foreach (KeyValuePair<string, uint> kvp in vids)
        {
            engine.Roles.Bind(kvp.Key, kvp.Value);
            SecsItem initial = kvp.Key == GemSemanticRoles.E90.SubstrateState ? SecsItem.U1(0) : SecsItem.A(string.Empty);
            engine.Variables.RegisterSvid(kvp.Value, kvp.Key, initial);
        }
    }

    [Theory]
    [InlineData("RobotArm1", "Transfer", E90SubstrateTransportState.AtWork)]
    [InlineData("Chamber1", "ProcessChamber", E90SubstrateTransportState.AtWork)]
    [InlineData("LP2.Slot1", "Destination", E90SubstrateTransportState.AtDestination)]
    public async Task TransferSubstrate_UpdatesLocationOccupancyAndTransportState(
        string targetLocationId,
        string targetLocationType,
        E90SubstrateTransportState expectedTransport)
    {
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero));
        var oss = new E39ObjectServiceManager();
        var manager = new E90SubstrateManager(oss, timeProvider: timeProvider);

        E90SubstrateLocation source = manager.RegisterLocation("LP1.Slot1", "CarrierSlot");
        E90SubstrateLocation target = manager.RegisterLocation(targetLocationId, targetLocationType);

        E90Substrate substrate = await manager.CreateSubstrateAsync("WAFER-01", "LP1.Slot1", lotId: "LOT-A", sourceCarrierId: "CARR01", sourceSlot: 1);
        timeProvider.Advance(TimeSpan.FromSeconds(5));

        (await manager.TransferSubstrateAsync("WAFER-01", targetLocationId)).Should().BeTrue();

        source.IsOccupied.Should().BeFalse();
        target.IsOccupied.Should().BeTrue();
        target.SubstrateId.Should().Be("WAFER-01");
        substrate.CurrentLocationId.Should().Be(targetLocationId);
        substrate.TransportState.Should().Be(expectedTransport);
        substrate.History.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("mark-lost", null, E90SubstrateProcessingState.Lost, false)]
    [InlineData("recover-same-loc", null, E90SubstrateProcessingState.NeedsProcessing, true)]
    [InlineData("recover-new-loc", "LP2.Slot1", E90SubstrateProcessingState.NeedsProcessing, true)]
    [InlineData("skip", null, E90SubstrateProcessingState.Skipped, false)]
    public async Task ManualExceptionAndRecoveryPaths_UpdateStateLocationAndVariables(
        string scenario,
        string? recoveryLocation,
        E90SubstrateProcessingState expectedState,
        bool expectLocationOccupied)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        BindE90Roles(engine);

        var oss = new E39ObjectServiceManager();
        var manager = new E90SubstrateManager(oss, engine);
        E90SubstrateLocation chamber = manager.RegisterLocation("Chamber1", "ProcessChamber");
        E90SubstrateLocation lp2 = manager.RegisterLocation("LP2.Slot1", "Destination");

        E90Substrate wafer = await manager.CreateSubstrateAsync("W01", "Chamber1");

        switch (scenario)
        {
            case "mark-lost":
                (await manager.MarkLostAsync("W01", "Dropped")).Should().BeTrue();
                (await manager.TransferSubstrateAsync("W01", "LP2.Slot1")).Should().BeFalse();
                break;
            case "recover-same-loc":
                (await manager.StartProcessingAsync("W01", "RCP-1")).Should().BeTrue();
                (await manager.CompleteProcessingAsync("W01", E90SubstrateProcessingState.Aborted)).Should().BeTrue();
                (await manager.RecoverSubstrateAsync("W01")).Should().BeTrue();
                break;
            case "recover-new-loc":
                (await manager.MarkLostAsync("W01", "SensorLost")).Should().BeTrue();
                (await manager.RecoverSubstrateAsync("W01", recoveryLocation)).Should().BeTrue();
                lp2.IsOccupied.Should().BeTrue();
                wafer.TransportState.Should().Be(E90SubstrateTransportState.AtDestination);
                break;
            case "skip":
                (await manager.SkipSubstrateAsync("W01", "OperatorSkip")).Should().BeTrue();
                break;
        }

        wafer.ProcessingState.Should().Be(expectedState);
        if (recoveryLocation is null)
        {
            chamber.IsOccupied.Should().Be(expectLocationOccupied || scenario == "skip");
        }
        else
        {
            chamber.IsOccupied.Should().BeFalse();
        }

        engine.Variables.TryGetValue(new GemId(6103), out SecsItem? stateVar).Should().BeTrue();
        stateVar!.GetU1().Should().Be((byte)expectedState);
    }

    [Fact]
    public async Task FullSubstrateLifecycle_EmitsSemanticCeids_AndProjectsToE39S14F1()
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        engine.State.EnableComm();
        engine.State.EstablishComm();
        engine.State.GoRemote();
        BindE90Roles(engine);

        var oss = new E39ObjectServiceManager();
        oss.RegisterHandlers(engine.Router);
        var manager = new E90SubstrateManager(oss, engine);

        manager.RegisterLocation("LP1.Slot1", "CarrierSlot");
        manager.RegisterLocation("Chamber1", "ProcessChamber");
        manager.RegisterLocation("LP1.Slot2", "Destination");

        E90Substrate wafer = await manager.CreateSubstrateAsync(
            "WAFER-99",
            "LP1.Slot1",
            lotId: "LOT-300",
            sourceCarrierId: "FOUP-01",
            sourceSlot: 1,
            destinationLocationId: "LP1.Slot2");

        (await manager.TransferSubstrateAsync("WAFER-99", "Chamber1")).Should().BeTrue();
        (await manager.StartProcessingAsync("WAFER-99", "ETCH_V2")).Should().BeTrue();
        (await manager.CompleteProcessingAsync("WAFER-99", E90SubstrateProcessingState.Processed)).Should().BeTrue();
        (await manager.TransferSubstrateAsync("WAFER-99", "LP1.Slot2")).Should().BeTrue();

        wafer.TransportState.Should().Be(E90SubstrateTransportState.AtDestination);
        wafer.ProcessingState.Should().Be(E90SubstrateProcessingState.Processed);
        wafer.RecipeId.Should().Be("ETCH_V2");

        // Query Substrate via E39 S14F1
        SecsItem s14f1 = SecsItem.L(
            SecsItem.A("Substrate:WAFER-99"),
            SecsItem.A("Substrate"),
            SecsItem.L(),
            SecsItem.L(),
            SecsItem.L(
                SecsItem.A("SubstLocID"),
                SecsItem.A("SubstTransportState"),
                SecsItem.A("SubstProcessingState"),
                SecsItem.A("LotID")));
        await engine.Router.DispatchAsync(transport, HsmsMessage.CreateData(1, 14, 1, replyExpected: true, systemBytes: 100, s14f1));
        transport.Replies.TryDequeue(out var s14f2).Should().BeTrue();
        s14f2.Body![0][0][1][0][1].GetString().Should().Be("LP1.Slot2");
        s14f2.Body![0][0][1][1][1].GetU1().Should().Be((byte)E90SubstrateTransportState.AtDestination);
        s14f2.Body![0][0][1][2][1].GetU1().Should().Be((byte)E90SubstrateProcessingState.Processed);
        s14f2.Body![0][0][1][3][1].GetString().Should().Be("LOT-300");

        // Query SubstrateLocation via E39 S14F1
        SecsItem locQuery = SecsItem.L(
            SecsItem.A("SubstrateLocation:LP1.Slot2"),
            SecsItem.A("SubstrateLocation"),
            SecsItem.L(),
            SecsItem.L(),
            SecsItem.L(SecsItem.A("SubstLocState"), SecsItem.A("SubstID")));
        await engine.Router.DispatchAsync(transport, HsmsMessage.CreateData(1, 14, 1, replyExpected: true, systemBytes: 101, locQuery));
        transport.Replies.TryDequeue(out var locReply).Should().BeTrue();
        locReply.Body![0][0][1][0][1].GetU1().Should().Be((byte)E90LocationState.Occupied);
        locReply.Body![0][0][1][1][1].GetString().Should().Be("WAFER-99");

        // Remove substrate
        (await manager.RemoveSubstrateAsync("WAFER-99")).Should().BeTrue();
        oss.Store.TryGet("Substrate", "WAFER-99", out _).Should().BeFalse();

        // 5 S6F11 primary events emitted (Created, 2x LocationChanged, ProcessingStarted, ProcessingCompleted, Removed -> 6 total)
        transport.SentPrimaries.Should().HaveCount(6);
        transport.SentPrimaries.Should().OnlyContain(p => p.Stream == 6 && p.Function == 11);
    }
}
