namespace Kable.Gem300.Tests.E87;

using System.Threading.Tasks;
using Common.Testing.Traits;
using Shouldly;
using Kable.Gem;
using Kable.Gem.Dialects;
using Kable.Gem300.E39;
using Kable.Gem300.E87;
using Kable.Gem300.Tests.TestHelpers;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E87CarrierActionsTheoryTests
{
    private static Task<SecsItem> SendAsync(
        GemEngine engine,
        FakeGemTransport transport,
        byte function,
        SecsItem body)
    {
        return DispatchInternalAsync(engine, transport, function, body);
    }

    private static async Task<SecsItem> DispatchInternalAsync(
        GemEngine engine,
        FakeGemTransport transport,
        byte function,
        SecsItem body)
    {
        await engine.Router.DispatchAsync(
            transport,
            HsmsMessage.CreateData(1, 3, function, replyExpected: true, systemBytes: 42, body));
        transport.Replies.TryDequeue(out var reply).ShouldBeTrue();
        return reply.Body!;
    }

    [Theory]
    [InlineData("CancelCarrier", false, E87Caack.Ok, E87TransferState.ReadyToUnload)]
    [InlineData("CancelCarrierAtPort", false, E87Caack.Ok, E87TransferState.ReadyToUnload)]
    [InlineData("CancelCarrier", true, E87Caack.CannotPerformNow, E87TransferState.TransferBlocked)]
    [InlineData("CancelCarrierAtPort", true, E87Caack.CannotPerformNow, E87TransferState.TransferBlocked)]
    [InlineData("CancelBind", false, E87Caack.CannotPerformNow, E87TransferState.TransferBlocked)]
    public async Task S3F17_CancelActions_RespectAccessingAndPresenceGuards(
        string action,
        bool startAccess,
        E87Caack expectedCaack,
        E87TransferState expectedPortState)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        var cms = new E87CarrierManager(oss, engine, new E87Options
        {
            BypassCarrierIdVerification = true,
            BypassSlotMapVerification = true,
            DefaultSlotCapacity = 2
        });
        cms.RegisterHandlers(engine.Router);
        E87LoadPortStateMachine port = cms.RegisterLoadPort(1);

        E87CarrierStateMachine carrier = await cms.CarrierArrivedAsync(1, "CARR01", [E87SlotState.CorrectlyOccupied, E87SlotState.Empty]);
        if (startAccess)
        {
            carrier.TryStartAccess().ShouldBeTrue();
        }

        SecsItem s3f17 = SecsItem.L(SecsItem.U4(1), SecsItem.A(action), SecsItem.A("CARR01"), SecsItem.U1(1), SecsItem.L());
        SecsItem ack = await SendAsync(engine, transport, 17, s3f17);

        ((E87Caack)ack[0].GetU1()).ShouldBe(expectedCaack);
        port.TransferState.ShouldBe(expectedPortState);
    }

    [Theory]
    [InlineData(true, "ChangeAccess", "ACCESSMODE", 0, E87Caack.Ok)]
    [InlineData(true, "CancelReservationAtPort", null, 0, E87Caack.CannotPerformNow)]
    [InlineData(false, "ChangeServiceStatus", "SERVICESTATUS", 0, E87Caack.Ok)]
    [InlineData(false, "CancelReservationAtPort", null, 0, E87Caack.Ok)]
    [InlineData(false, "CancelCarrierAtPort", null, 0, E87Caack.CannotPerformNow)]
    public async Task S3F17_And_S3F25_PortStateActions_ValidatePreconditions(
        bool useS3F17,
        string action,
        string? paramName,
        byte paramValue,
        E87Caack expectedCaack)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        var cms = new E87CarrierManager(oss, engine);
        cms.RegisterHandlers(engine.Router);
        E87LoadPortStateMachine port = cms.RegisterLoadPort(1);

        if (!useS3F17 && action == "CancelReservationAtPort")
        {
            port.TryReserve().ShouldBeTrue();
        }

        SecsItem paramList = paramName is null
            ? SecsItem.L()
            : SecsItem.L(SecsItem.L(SecsItem.A(paramName), SecsItem.U1(paramValue)));

        SecsItem body = useS3F17
            ? SecsItem.L(SecsItem.U4(2), SecsItem.A(action), SecsItem.A(string.Empty), SecsItem.U1(1), paramList)
            : SecsItem.L(SecsItem.A(action), SecsItem.U1(1), paramList);

        SecsItem ack = await SendAsync(engine, transport, useS3F17 ? (byte)17 : (byte)25, body);
        ((E87Caack)ack[0].GetU1()).ShouldBe(expectedCaack);
    }
}
