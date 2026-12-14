namespace Kable.Gem.Tests.G1;

using System;
using Kable.Gem.Data;
using Kable.Gem.Diagnostics;
using Kable.Gem.Events;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemDiagnosticAndNamelistTests
{
    [Fact]
    public void S1F21_DataVariableNamelist_ReturnsSelectedAllAndEmptyForUnknown()
    {
        var registry = new GemVariableRegistry();
        registry.RegisterSvid(100, "Temp", SecsItem.F8(25.0), "C");
        registry.RegisterDvid(201, "LotId", SecsItemFormat.Ascii, defaultValue: SecsItem.A("L1"), units: "id");
        registry.RegisterDvid(202, "WaferId", SecsItemFormat.Ascii, defaultValue: SecsItem.A("W1"), units: "slot");
        var handlers = new GemVariableHandlers(registry);

        // Selected DVID + unknown DVID + SVID queried as DVID
        SecsItem selected = handlers.HandleS1F21(SecsItem.L(SecsItem.U4(201), SecsItem.U4(9999), SecsItem.U4(100)));
        selected.Count.ShouldBe(3);
        selected[0][0].GetU4().ShouldBe(201u);
        selected[0][1].GetString().ShouldBe("LotId");
        selected[0][2].GetString().ShouldBe("id");

        selected[1][0].GetU4().ShouldBe(9999u);
        selected[1][1].GetString().ShouldBe(string.Empty);
        selected[1][2].GetString().ShouldBe(string.Empty);

        selected[2][0].GetU4().ShouldBe(100u);
        selected[2][1].GetString().ShouldBe(string.Empty);

        // Empty list returns only registered DVIDs
        SecsItem all = handlers.HandleS1F21(SecsItem.L());
        all.Count.ShouldBe(2);
        all[0][0].GetU4().ShouldBe(201u);
        all[1][0].GetU4().ShouldBe(202u);
    }

    [Fact]
    public void S1F23_CollectionEventNamelist_ReturnsLinkedVidsAndAllRegistered()
    {
        var vars = new GemVariableRegistry();
        vars.RegisterSvid(101, "Temp", SecsItem.F8(25.0));
        vars.RegisterDvid(201, "LotId", SecsItemFormat.Ascii);
        vars.RegisterDvid(202, "Slot", SecsItemFormat.U1);

        var events = new GemEventManager(vars);
        events.RegisterEvent(new GemEventDefinition(1000, "LotStart"));
        events.RegisterEvent(new GemEventDefinition(1001, "LotEnd"));
        _ = events.DefineReports([
            new GemReportDefinition(10, [101, 201]),
            new GemReportDefinition(11, [201, 202])
        ]);
        _ = events.LinkEventReports([(1000, [10, 11])]);
        var handlers = new GemEventHandlers(events);

        SecsItem selected = handlers.HandleS1F23(SecsItem.L(SecsItem.U4(1000), SecsItem.U4(9999)));
        selected.Count.ShouldBe(2);
        selected[0][0].GetU4().ShouldBe(1000u);
        selected[0][1].GetString().ShouldBe("LotStart");
        selected[0][2].Count.ShouldBe(3);
        selected[0][2][0].GetU4().ShouldBe(101u);
        selected[0][2][1].GetU4().ShouldBe(201u);
        selected[0][2][2].GetU4().ShouldBe(202u);

        selected[1][0].GetU4().ShouldBe(9999u);
        selected[1][1].GetString().ShouldBe(string.Empty);
        selected[1][2].Items.ShouldBeEmpty();

        SecsItem all = handlers.HandleS1F23(SecsItem.L());
        all.Count.ShouldBe(2);
        all[0][0].GetU4().ShouldBe(1000u);
        all[1][0].GetU4().ShouldBe(1001u);
        all[1][2].Items.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x00, 0xFF, 0xA5, 0x5A })]
    [InlineData(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 })]
    public void S2F25_LoopbackDiagnostic_EchoesBinaryByteForByte(byte[] payload)
    {
        var handlers = new GemDiagnosticHandlers();

        SecsItem reply = handlers.HandleS2F25(SecsItem.B(payload));

        reply.Format.ShouldBe(SecsItemFormat.Binary);
        reply.GetBytes().ToArray().ShouldBe(payload);
    }

    [Theory]
    [InlineData(1u, 1024ul, 1024L * 1024, false, GemMultiBlockGrant.Ok, GemMultiBlockGrant.Ok)]
    [InlineData(2u, 1024L * 1024, 1024L * 1024, false, GemMultiBlockGrant.Ok, GemMultiBlockGrant.Ok)]
    [InlineData(3u, 1024ul, 1024L * 1024, false, GemMultiBlockGrant.AlreadyHave, GemMultiBlockGrant.AlreadyHave)]
    [InlineData(4u, 1024L * 1024 + 1, 1024L * 1024, false, GemMultiBlockGrant.Ok, GemMultiBlockGrant.NoSpace)]
    [InlineData(5u, 100ul, 1024L * 1024, true, GemMultiBlockGrant.Ok, GemMultiBlockGrant.Busy)]
    public void S2F39_MultiBlockInquire_ReturnsExpectedGrant(
        uint dataId,
        ulong dataLength,
        long maxLength,
        bool busy,
        GemMultiBlockGrant policyResult,
        GemMultiBlockGrant expectedGrant)
    {
        var options = new GemOptions { MaxMultiBlockLength = maxLength };
        var handlers = new GemDiagnosticHandlers(options)
        {
            IsMultiBlockBusy = busy,
            MultiBlockPolicy = (_, _) => policyResult
        };

        SecsItem reply = handlers.HandleS2F39(SecsItem.L(SecsItem.U4(dataId), SecsItem.U8(dataLength)));

        reply.GetBytes()[0].ShouldBe((byte)expectedGrant);
    }

    [Fact]
    public void S2F39_InvalidDataIdAndDefaults_AndMalformedInputs_BehaveAsExpected()
    {
        var defaultOptions = new GemOptions();
        defaultOptions.MaxMultiBlockLength.ShouldBe(1024L * 1024);

        var diag = new GemDiagnosticHandlers(defaultOptions);
        SecsItem badDataId = diag.HandleS2F39(SecsItem.L(SecsItem.I4(-1), SecsItem.U4(64)));
        badDataId.GetBytes()[0].ShouldBe((byte)GemMultiBlockGrant.InvalidDataId);

        Should.Throw<FormatException>(() => diag.HandleS2F25(SecsItem.A("NOT_BINARY")));
        Should.Throw<FormatException>(() => diag.HandleS2F39(SecsItem.L(SecsItem.U4(1))));
        Should.Throw<FormatException>(() => diag.HandleS2F39(SecsItem.L(SecsItem.A("BAD"), SecsItem.U4(10))));
        Should.Throw<FormatException>(() => diag.HandleS2F39(SecsItem.L(SecsItem.U4(1), SecsItem.I4(-5))));
    }
}
