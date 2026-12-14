namespace Kable.Gem300.Tests.E87;

using System.Threading.Tasks;
using Common.Testing.Traits;
using System.Linq;
using Shouldly;
using Kable.Gem;
using Kable.Gem.Dialects;
using Kable.Gem300.E39;
using Kable.Gem300.E87;
using Kable.Gem300.Tests.Acceptance;
using Kable.Gem300.Tests.TestHelpers;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E87ChangeAccessTests
{
    [Theory]
    [InlineData((byte)0, new byte[0], false, E87Caack.Ok, 0, E87AccessMode.Manual, E87AccessMode.Manual)]
    [InlineData((byte)1, new byte[0], false, E87Caack.Ok, 0, E87AccessMode.Auto, E87AccessMode.Auto)]
    [InlineData((byte)0, new byte[] { 1 }, false, E87Caack.Ok, 0, E87AccessMode.Manual, E87AccessMode.Auto)]
    [InlineData((byte)0, new byte[] { 1, 2 }, false, E87Caack.Ok, 0, E87AccessMode.Manual, E87AccessMode.Manual)]
    [InlineData((byte)0, new byte[0], true, E87Caack.PerformedWithErrors, 1, E87AccessMode.Manual, E87AccessMode.Auto)]
    [InlineData((byte)0, new byte[] { 1, 99 }, false, E87Caack.PerformedWithErrors, 1, E87AccessMode.Manual, E87AccessMode.Auto)]
    [InlineData((byte)0, new byte[] { 99 }, false, E87Caack.InvalidDataOrArgument, 1, E87AccessMode.Auto, E87AccessMode.Auto)]
    [InlineData((byte)0, new byte[] { 2 }, true, E87Caack.CannotPerformNow, 1, E87AccessMode.Auto, E87AccessMode.Auto)]
    [InlineData((byte)9, new byte[] { 1 }, false, E87Caack.InvalidDataOrArgument, 1, E87AccessMode.Auto, E87AccessMode.Auto)]
    public async Task S3F27_ChangeAccess_HandlesAllPortsSpecificPartialAndInvalidMode(
        byte modeByte,
        byte[] requestedPorts,
        bool port2OutOfService,
        E87Caack expectedCaack,
        int expectedErrorCount,
        E87AccessMode expectedPort1Mode,
        E87AccessMode expectedPort2Mode)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        var cms = new E87CarrierManager(oss, engine);
        cms.RegisterHandlers(engine.Router);

        E87LoadPortStateMachine lp1 = cms.RegisterLoadPort(1);
        E87LoadPortStateMachine lp2 = cms.RegisterLoadPort(2);
        if (port2OutOfService)
        {
            lp2.TrySetOutOfService().ShouldBeTrue();
        }

        var portItems = new SecsItem[requestedPorts.Length];
        for (int i = 0; i < requestedPorts.Length; i++)
        {
            portItems[i] = SecsItem.U1(requestedPorts[i]);
        }

        SecsItem body = SecsItem.L(SecsItem.U1(modeByte), SecsItem.L(portItems));
        await engine.Router.DispatchAsync(
            transport,
            HsmsMessage.CreateData(1, 3, 27, replyExpected: true, systemBytes: 77, body));

        transport.Replies.TryDequeue(out var reply).ShouldBeTrue();
        reply.Primary.Header.Stream.ShouldBe((byte)3);
        reply.Primary.Header.Function.ShouldBe((byte)27);

        E87ChangeAccessResult decoded = E87SecsCodec.DecodeS3F28(reply.Body, "S3F28");
        decoded.Caack.ShouldBe(expectedCaack);
        decoded.Errors.Count().ShouldBe(expectedErrorCount);
        lp1.AccessMode.ShouldBe(expectedPort1Mode);
        lp2.AccessMode.ShouldBe(expectedPort2Mode);
    }

    [Fact]
    public async Task S3F27_WhenNoLoadPortsRegistered_ReturnsCannotPerformNow()
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        var cms = new E87CarrierManager(oss, engine);
        cms.RegisterHandlers(engine.Router);

        SecsItem body = SecsItem.L(SecsItem.U1(0), SecsItem.L());
        await engine.Router.DispatchAsync(
            transport,
            HsmsMessage.CreateData(1, 3, 27, replyExpected: true, systemBytes: 88, body));

        transport.Replies.TryDequeue(out var reply).ShouldBeTrue();
        E87ChangeAccessResult decoded = E87SecsCodec.DecodeS3F28(reply.Body, "S3F28");
        decoded.Caack.ShouldBe(E87Caack.CannotPerformNow);
        decoded.Errors.Where(e => e.PortId == 0).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task HostSimulator_ChangeAccessS3F27Async_RoundTripsOverLoopback()
    {
        await using var pair = await Gem300AcceptancePair.CreateAsync();
        await pair.Host.Gem.EstablishCommAsync();
        (await pair.Host.Gem.RequestOfflineAsync()).ShouldBe((byte)0);
        (await pair.Host.Gem.RequestOnlineAsync()).ShouldBe((byte)0);

        E87ChangeAccessResult toManual = await pair.Host.E87.ChangeAccessS3F27Async(E87AccessMode.Manual);
        toManual.Succeeded.ShouldBeTrue();
        pair.Equipment.E87.TryGetLoadPort(1, out E87LoadPortStateMachine? lp1).ShouldBeTrue();
        lp1!.AccessMode.ShouldBe(E87AccessMode.Manual);

        E87ChangeAccessResult partial = await pair.Host.E87.ChangeAccessS3F27Async(E87AccessMode.Auto, [1, 77]);
        partial.Caack.ShouldBe(E87Caack.PerformedWithErrors);
        partial.Errors.Where(e => e.PortId == 77).ShouldHaveSingleItem();
        lp1.AccessMode.ShouldBe(E87AccessMode.Auto);
    }
}
