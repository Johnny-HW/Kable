namespace Kable.Gem300.Tests.E142;

using System.Threading.Tasks;
using Common.Testing.Traits;
using Shouldly;
using Kable.Gem;
using Kable.Gem.Dialects;
using Kable.Gem300.E142;
using Kable.Gem300.E39;
using Kable.Gem300.E90;
using Kable.Gem300.Tests.TestHelpers;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E142E90BridgeTests
{
    [Fact]
    public async Task Bridge_ProjectsMapStatisticsAndMetadataIntoE90AndE39S14F1()
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        oss.RegisterHandlers(engine.Router);
        var e90 = new E90SubstrateManager(oss, engine);
        e90.RegisterLocation("LP1.Slot1", "CarrierSlot");

        var bridge = new E142E90Bridge(e90, oss);
        var mapData = new E142MapData(
            [new E142Layout("WAFER-2x3", 3, 2)],
            [new E142Substrate("WAFER-01", "Wafer", "LOT-E142", SlotNumber: 1)],
            [
                new E142SubstrateMap(
                    "WAFER-01",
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

        E90Substrate wafer = await bridge.ProjectOrCreateAsync(mapData, "WAFER-01", "LP1.Slot1", sourceCarrierId: "CARR01", sourceSlot: 1);
        wafer.LotId.ShouldBe("LOT-E142");
        wafer.SnapshotAttributes()["MapPassDies"].GetU4().ShouldBe(3u);
        wafer.SnapshotAttributes()["MapFailDies"].GetU4().ShouldBe(1u);
        wafer.SnapshotAttributes()["MapNullDies"].GetU4().ShouldBe(2u);

        SecsItem s14f1 = SecsItem.L(
            SecsItem.A("Substrate:WAFER-01"),
            SecsItem.A("Substrate"),
            SecsItem.L(),
            SecsItem.L(),
            SecsItem.L(
                SecsItem.A("MapLayoutId"),
                SecsItem.A("MapOrientation"),
                SecsItem.A("MapPassDies"),
                SecsItem.A("MapFailDies")));

        await engine.Router.DispatchAsync(
            transport,
            HsmsMessage.CreateData(1, 14, 1, replyExpected: true, systemBytes: 55, s14f1));

        transport.Replies.TryDequeue(out var reply).ShouldBeTrue();
        SecsItem attrs = reply.Body![0][0][1];
        attrs[0][1].GetString().ShouldBe("WAFER-2x3");
        attrs[1][1].GetU2().ShouldBe((ushort)90);
        attrs[2][1].GetU4().ShouldBe(3u);
        attrs[3][1].GetU4().ShouldBe(1u);
    }

    [Fact]
    public void TryProject_ReturnsFalse_WhenSubstrateDoesNotExist()
    {
        var oss = new E39ObjectServiceManager();
        var e90 = new E90SubstrateManager(oss);
        var bridge = new E142E90Bridge(e90, oss);
        var mapData = new E142MapData(
            [new E142Layout("L1", 1, 1)],
            [],
            [
                new E142SubstrateMap(
                    "MISSING",
                    "L1",
                    E142OriginLocation.UpperLeft,
                    E142Orientation.Deg0,
                    [new E142Overlay("M1", E142BinCodeFormat.Ascii, ".", [["1"]], [])])
            ]);

        bridge.TryProject(mapData, "MISSING", out E142MapStatistics? stats).ShouldBeFalse();
        stats.ShouldBeNull();
    }
}
