namespace Kable.Gem300.Tests.E87;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Shouldly;
using Kable.Gem;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Gem300.E39;
using Kable.Gem300.E87;
using Kable.Gem300.Tests.TestHelpers;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E87CarrierManagerTests
{
    private static async Task<SecsItem> SendS3F17Async(
        GemEngine engine,
        FakeGemTransport transport,
        string action,
        string carrierId,
        byte portId,
        params (string Key, SecsItem Value)[] attrs)
    {
        var attrItems = new SecsItem[attrs.Length];
        for (int i = 0; i < attrs.Length; i++)
        {
            attrItems[i] = SecsItem.L(SecsItem.A(attrs[i].Key), attrs[i].Value);
        }

        SecsItem body = SecsItem.L(
            SecsItem.U4(1),
            SecsItem.A(action),
            SecsItem.A(carrierId),
            SecsItem.U1(portId),
            SecsItem.L(attrItems));

        await engine.Router.DispatchAsync(
            transport,
            HsmsMessage.CreateData(1, 3, 17, replyExpected: true, systemBytes: 10, body));
        transport.Replies.TryDequeue(out var reply).ShouldBeTrue();
        return reply.Body!;
    }

    private static async Task<SecsItem> SendS3F25Async(
        GemEngine engine,
        FakeGemTransport transport,
        string action,
        byte portId,
        params (string Key, SecsItem Value)[] attrs)
    {
        var attrItems = new SecsItem[attrs.Length];
        for (int i = 0; i < attrs.Length; i++)
        {
            attrItems[i] = SecsItem.L(SecsItem.A(attrs[i].Key), attrs[i].Value);
        }

        SecsItem body = SecsItem.L(SecsItem.A(action), SecsItem.U1(portId), SecsItem.L(attrItems));
        await engine.Router.DispatchAsync(
            transport,
            HsmsMessage.CreateData(1, 3, 25, replyExpected: true, systemBytes: 11, body));
        transport.Replies.TryDequeue(out var reply).ShouldBeTrue();
        return reply.Body!;
    }

    [Theory]
    [InlineData(false, false, false, E87CarrierIdStatus.WaitingForHost, E87SlotMapStatus.WaitingForHost)]
    [InlineData(true, false, false, E87CarrierIdStatus.IdVerificationOk, E87SlotMapStatus.WaitingForHost)]
    [InlineData(true, true, false, E87CarrierIdStatus.IdVerificationOk, E87SlotMapStatus.SlotMapVerificationOk)]
    [InlineData(true, true, true, E87CarrierIdStatus.IdVerificationOk, E87SlotMapStatus.SlotMapVerificationOk)]
    public async Task Arrival_And_SlotMap_RespectBypassAndAutoProceedOptions(
        bool bypassId,
        bool bypassSlotMap,
        bool autoProceed,
        E87CarrierIdStatus expectedIdStatus,
        E87SlotMapStatus expectedSlotMapStatus)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        var cms = new E87CarrierManager(oss, engine, new E87Options
        {
            BypassCarrierIdVerification = bypassId,
            BypassSlotMapVerification = bypassSlotMap,
            AutoProceedOnIdVerified = autoProceed,
            DefaultSlotCapacity = 2
        });
        cms.RegisterLoadPort(1);

        E87CarrierStateMachine carrier = await cms.CarrierArrivedAsync(1, "CARR01", [E87SlotState.CorrectlyOccupied, E87SlotState.Empty]);
        carrier.IdStatus.ShouldBe(expectedIdStatus);
        carrier.SlotMapStatus.ShouldBe(expectedSlotMapStatus);
    }

    [Theory]
    [InlineData("Bind", "CARR01", (byte)1, E87Caack.Ok)]
    [InlineData("Bind", "CARR01", (byte)99, E87Caack.InvalidDataOrArgument)]
    [InlineData("ReserveAtPort", "", (byte)1, E87Caack.Ok)]
    [InlineData("UnknownAction", "CARR01", (byte)1, E87Caack.InvalidCommand)]
    public async Task S3F17_HandlesActionsAndInvalidRejections(
        string action,
        string carrierId,
        byte portId,
        E87Caack expectedCaack)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        var cms = new E87CarrierManager(oss, engine);
        cms.RegisterHandlers(engine.Router);
        cms.RegisterLoadPort(1);

        SecsItem ack = await SendS3F17Async(engine, transport, action, carrierId, portId);
        ((E87Caack)ack[0].GetU1()).ShouldBe(expectedCaack);
    }

    [Theory]
    [InlineData("ReserveAtPort", (byte)1, null, E87Caack.Ok)]
    [InlineData("ChangeAccess", (byte)1, "MANUAL", E87Caack.Ok)]
    [InlineData("ChangeAccess", (byte)1, "INVALID", E87Caack.InvalidDataOrArgument)]
    [InlineData("OutOfService", (byte)1, null, E87Caack.Ok)]
    [InlineData("InService", (byte)1, null, E87Caack.CannotPerformNow)]
    [InlineData("UnknownPortCmd", (byte)1, null, E87Caack.InvalidCommand)]
    public async Task S3F25_HandlesPortActionsAndRejections(
        string action,
        byte portId,
        string? modeText,
        E87Caack expectedCaack)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        var cms = new E87CarrierManager(oss, engine);
        cms.RegisterHandlers(engine.Router);
        cms.RegisterLoadPort(1);

        SecsItem ack = modeText is null
            ? await SendS3F25Async(engine, transport, action, portId)
            : await SendS3F25Async(engine, transport, action, portId, ("ACCESSMODE", SecsItem.A(modeText)));

        ((E87Caack)ack[0].GetU1()).ShouldBe(expectedCaack);
    }

    [Fact]
    public async Task FullCarrierLifecycle_EmitsSemanticCeids_AndProjectsToE39()
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        engine.State.EnableComm();
        engine.State.EstablishComm();
        engine.State.GoRemote();

        // Bind semantic roles cleanly at runtime (no hardcoded NDA numbers in library)
        var ceids = new Dictionary<string, uint>
        {
            [GemSemanticRoles.E87.CarrierArrived] = 5001,
            [GemSemanticRoles.E87.TransferBlocked] = 5002,
            [GemSemanticRoles.E87.CarrierIdRead] = 5003,
            [GemSemanticRoles.E87.CarrierIdVerified] = 5004,
            [GemSemanticRoles.E87.SlotMapVerified] = 5005,
            [GemSemanticRoles.E87.LoadPortReadyToUnload] = 5006,
            [GemSemanticRoles.E87.CarrierRemoved] = 5007,
            [GemSemanticRoles.E87.LoadPortReadyToLoad] = 5008
        };

        foreach (var kvp in ceids)
        {
            engine.Roles.Bind(kvp.Key, kvp.Value);
            engine.Events.RegisterEvent(new GemEventDefinition(kvp.Value, kvp.Key, EnabledByDefault: true));
        }

        var oss = new E39ObjectServiceManager();
        oss.RegisterHandlers(engine.Router);
        var cms = new E87CarrierManager(oss, engine, new E87Options { AutoProceedOnIdVerified = true, DefaultSlotCapacity = 2 });
        cms.RegisterHandlers(engine.Router);
        E87LoadPortStateMachine port = cms.RegisterLoadPort(1);

        // Bind -> CancelBind -> Re-Bind -> Arrival -> Proceed -> Release -> Remove
        (await SendS3F17Async(engine, transport, "Bind", "CARR01", 1))[0].GetU1().ShouldBe((byte)0);
        (await SendS3F17Async(engine, transport, "CancelBind", "CARR01", 1))[0].GetU1().ShouldBe((byte)0);
        (await SendS3F17Async(engine, transport, "Bind", "CARR01", 1))[0].GetU1().ShouldBe((byte)0);

        E87CarrierStateMachine carrier = await cms.CarrierArrivedAsync(1, "CARR01", [E87SlotState.CorrectlyOccupied, E87SlotState.Empty]);
        port.TransferState.ShouldBe(E87TransferState.TransferBlocked);

        // Host verifies ID & SlotMap via S3F17 ProceedWithCarrier (AutoProceedOnIdVerified = true)
        SecsItem proceedAck = await SendS3F17Async(engine, transport, "ProceedWithCarrier", "CARR01", 1);
        proceedAck[0].GetU1().ShouldBe((byte)0);
        carrier.IdStatus.ShouldBe(E87CarrierIdStatus.IdVerificationOk);
        carrier.SlotMapStatus.ShouldBe(E87SlotMapStatus.SlotMapVerificationOk);

        // Query Carrier via E39 S14F1
        SecsItem s14f1 = SecsItem.L(
            SecsItem.A("Carrier:CARR01"),
            SecsItem.A("Carrier"),
            SecsItem.L(),
            SecsItem.L(),
            SecsItem.L(SecsItem.A("CarrierIDStatus"), SecsItem.A("SlotMapStatus")));
        await engine.Router.DispatchAsync(transport, HsmsMessage.CreateData(1, 14, 1, replyExpected: true, systemBytes: 20, s14f1));
        transport.Replies.TryDequeue(out var s14f2).ShouldBeTrue();
        s14f2.Body![0][0][1][0][1].GetU1().ShouldBe((byte)E87CarrierIdStatus.IdVerificationOk);
        s14f2.Body![0][0][1][1][1].GetU1().ShouldBe((byte)E87SlotMapStatus.SlotMapVerificationOk);

        // Start & Complete access, then CarrierRelease -> ReadyToUnload -> CarrierRemoved -> ReadyToLoad
        carrier.TryStartAccess().ShouldBeTrue();
        (await SendS3F17Async(engine, transport, "CarrierRelease", "CARR01", 1))[0].GetU1().ShouldBe((byte)E87Caack.CannotPerformNow);

        carrier.TryCompleteAccess().ShouldBeTrue();
        (await SendS3F17Async(engine, transport, "CarrierRelease", "CARR01", 1))[0].GetU1().ShouldBe((byte)0);
        port.TransferState.ShouldBe(E87TransferState.ReadyToUnload);

        (await cms.CarrierRemovedAsync(1)).ShouldBeTrue();
        port.TransferState.ShouldBe(E87TransferState.ReadyToLoad);
        oss.Store.TryGet("Carrier", "CARR01", out _).ShouldBeFalse();

        transport.SentPrimaries.ShouldContain(p => p.Stream == 6 && p.Function == 11);
    }

    [Fact]
    public async Task ServiceCollection_AddKableGem300_WiresServicesAndHandlers()
    {
        var services = new ServiceCollection();
        await using var transport = new FakeGemTransport();
        services.AddSingleton<Gem.Abstractions.IGemTransport>(transport);
        services.AddKableGem();
        services.AddKableGem300(opt => opt.E87.BypassCarrierIdVerification = true);

        await using ServiceProvider sp = services.BuildServiceProvider();
        E39ObjectServiceManager oss = sp.GetRequiredService<E39ObjectServiceManager>();
        E87CarrierManager cms = sp.GetRequiredService<E87CarrierManager>();
        IGemEngine engine = sp.GetRequiredService<IGemEngine>();

        cms.Options.BypassCarrierIdVerification.ShouldBeTrue();
        cms.RegisterLoadPort(1);
        await engine.Router.DispatchAsync(transport, HsmsMessage.CreateData(1, 14, 5, replyExpected: true, systemBytes: 30, SecsItem.L()));
        transport.Replies.TryDequeue(out var f6).ShouldBeTrue();
        f6.Body![0].Items.ShouldContain(x => x.GetString() == "LoadPort");
        oss.Store.TryGet("LoadPort", "1", out _).ShouldBeTrue();
    }
}
