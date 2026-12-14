namespace Kable.Gem.Tests.G1;

using System;
using System.Collections.Generic;
using Kable.Gem.Data;
using Kable.Gem.Events;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemEventManagerTests
{
    private static (GemVariableRegistry Vars, GemEventManager Events, GemEventHandlers Handlers) CreateContext()
    {
        var vars = new GemVariableRegistry();
        vars.RegisterSvid(101, "ChamberTemp", SecsItem.F8(350.5), "C");
        vars.RegisterDvid(201, "LotId", SecsItemFormat.Ascii, defaultValue: SecsItem.A("NONE"));
        vars.RegisterDvid(202, "WaferSlot", SecsItemFormat.U1, defaultValue: SecsItem.U1(0));

        var events = new GemEventManager(vars);
        events.RegisterEvent(new GemEventDefinition(1000, "WaferStarted", EnabledByDefault: true));
        events.RegisterEvent(new GemEventDefinition(1001, "WaferCompleted", EnabledByDefault: false));

        var handlers = new GemEventHandlers(events);
        return (vars, events, handlers);
    }

    [Fact]
    public void S2F33_DefineDeleteAndValidateReports_ReturnsExpectedDrack()
    {
        var (_, events, handlers) = CreateContext();

        // Unknown VID -> DRACK 4
        SecsItem unknownVid = handlers.HandleS2F33(SecsItem.L(
            SecsItem.U4(1),
            SecsItem.L(SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(101), SecsItem.U4(9999))))));
        unknownVid.GetBytes()[0].ShouldBe((byte)4);
        events.GetReportVariableIds(10).ShouldBeEmpty();

        // Valid define -> DRACK 0
        SecsItem defineOk = handlers.HandleS2F33(SecsItem.L(
            SecsItem.U4(2),
            SecsItem.L(
                SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(101), SecsItem.U4(201))),
                SecsItem.L(SecsItem.U4(11), SecsItem.L(SecsItem.U4(202))))));
        defineOk.GetBytes()[0].ShouldBe((byte)0);
        events.GetReportVariableIds(10).ShouldBe(new GemId[] { 101u, 201u });
        events.GetReportVariableIds(11).ShouldBe(new GemId[] { 202u });

        // Redefine existing RPTID under Overwrite policy -> DRACK 0, replaces VIDs
        SecsItem overwrite = handlers.HandleS2F33(SecsItem.L(
            SecsItem.U4(3),
            SecsItem.L(SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(101))))));
        overwrite.GetBytes()[0].ShouldBe((byte)0);
        events.GetReportVariableIds(10).ShouldBe(new GemId[] { 101u });

        // Duplicate RPTID within the same batch -> DRACK 3
        SecsItem dupInBatch = handlers.HandleS2F33(SecsItem.L(
            SecsItem.U4(30),
            SecsItem.L(
                SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(101))),
                SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(201))))));
        dupInBatch.GetBytes()[0].ShouldBe((byte)3);

        // Delete single report 10 via empty VID list
        SecsItem delSingle = handlers.HandleS2F33(SecsItem.L(
            SecsItem.U4(4),
            SecsItem.L(SecsItem.L(SecsItem.U4(10), SecsItem.L()))));
        delSingle.GetBytes()[0].ShouldBe((byte)0);
        events.GetReportVariableIds(10).ShouldBeEmpty();
        events.GetReportVariableIds(11).ShouldBe(new GemId[] { 202u });

        // Delete all reports via empty report list
        SecsItem delAll = handlers.HandleS2F33(SecsItem.L(SecsItem.U4(5), SecsItem.L()));
        delAll.GetBytes()[0].ShouldBe((byte)0);
        events.GetReportVariableIds(11).ShouldBeEmpty();
    }

    [Fact]
    public void S2F35_LinkUnlinkAndValidate_ReturnsExpectedLrack()
    {
        var (_, events, handlers) = CreateContext();
        handlers.HandleS2F33(SecsItem.L(
            SecsItem.U4(1),
            SecsItem.L(SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(101))))));

        // Unknown CEID -> LRACK 4
        SecsItem badCeid = handlers.HandleS2F35(SecsItem.L(
            SecsItem.U4(1),
            SecsItem.L(SecsItem.L(SecsItem.U4(9999), SecsItem.L(SecsItem.U4(10))))));
        badCeid.GetBytes()[0].ShouldBe((byte)4);

        // Unknown RPTID -> LRACK 5
        SecsItem badRptid = handlers.HandleS2F35(SecsItem.L(
            SecsItem.U4(2),
            SecsItem.L(SecsItem.L(SecsItem.U4(1000), SecsItem.L(SecsItem.U4(888))))));
        badRptid.GetBytes()[0].ShouldBe((byte)5);

        // Valid link -> LRACK 0
        SecsItem linkOk = handlers.HandleS2F35(SecsItem.L(
            SecsItem.U4(3),
            SecsItem.L(SecsItem.L(SecsItem.U4(1000), SecsItem.L(SecsItem.U4(10))))));
        linkOk.GetBytes()[0].ShouldBe((byte)0);
        events.GetLinkedReportIds(1000).ShouldBe(new GemId[] { 10u });

        // Duplicate CEID within the same batch -> LRACK 3
        SecsItem dupInBatch = handlers.HandleS2F35(SecsItem.L(
            SecsItem.U4(4),
            SecsItem.L(
                SecsItem.L(SecsItem.U4(1000), SecsItem.L(SecsItem.U4(10))),
                SecsItem.L(SecsItem.U4(1000), SecsItem.L(SecsItem.U4(10))))));
        dupInBatch.GetBytes()[0].ShouldBe((byte)3);

        // Unlink single CEID
        SecsItem unlinkSingle = handlers.HandleS2F35(SecsItem.L(
            SecsItem.U4(5),
            SecsItem.L(SecsItem.L(SecsItem.U4(1000), SecsItem.L()))));
        unlinkSingle.GetBytes()[0].ShouldBe((byte)0);
        events.GetLinkedReportIds(1000).ShouldBeEmpty();
    }

    [Fact]
    public void S2F37_EnableDisableAndS6F11_S6F15_BuildExpectedReports()
    {
        var (_, events, handlers) = CreateContext();
        handlers.HandleS2F33(SecsItem.L(
            SecsItem.U4(1),
            SecsItem.L(SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(101), SecsItem.U4(201), SecsItem.U4(202))))));
        handlers.HandleS2F35(SecsItem.L(
            SecsItem.U4(2),
            SecsItem.L(SecsItem.L(SecsItem.U4(1000), SecsItem.L(SecsItem.U4(10))))));

        events.IsEventEnabled(1000).ShouldBeTrue();
        events.IsEventEnabled(1001).ShouldBeFalse();

        // Unknown CEID -> ERACK 1
        SecsItem unknownErack = handlers.HandleS2F37(SecsItem.L(SecsItem.Bool(true), SecsItem.L(SecsItem.U4(4040))));
        unknownErack.GetBytes()[0].ShouldBe((byte)1);

        // Enable all -> ERACK 0
        SecsItem enableAll = handlers.HandleS2F37(SecsItem.L(SecsItem.Bool(true), SecsItem.L()));
        enableAll.GetBytes()[0].ShouldBe((byte)0);
        events.IsEventEnabled(1001).ShouldBeTrue();

        // Disable specific -> ERACK 0
        SecsItem disableOne = handlers.HandleS2F37(SecsItem.L(SecsItem.Bool(false), SecsItem.L(SecsItem.U4(1001))));
        disableOne.GetBytes()[0].ShouldBe((byte)0);
        events.IsEventEnabled(1001).ShouldBeFalse();

        // BuildEventReportBody with DVID overrides
        var overrides = new Dictionary<GemId, SecsItem>
        {
            [201] = SecsItem.A("LOT-99"),
            [202] = SecsItem.U1(12)
        };
        SecsItem s6f11 = events.BuildEventReportBody(1000, overrides);
        s6f11.Count.ShouldBe(3);
        uint dataId1 = s6f11[0].GetU4();
        s6f11[1].GetU4().ShouldBe((uint)1000);
        s6f11[2].Items.ShouldHaveSingleItem();
        SecsItem rpt = s6f11[2][0];
        rpt[0].GetU4().ShouldBe((uint)10);
        rpt[1][0].GetF8().ShouldBe(350.5);
        rpt[1][1].GetString().ShouldBe("LOT-99");
        rpt[1][2].GetU1().ShouldBe((byte)12);

        // S6F15 Event Report Request increments DATAID and uses registry defaults
        SecsItem s6f16 = handlers.HandleS6F15(SecsItem.U4(1000));
        (s6f16[0].GetU4() > dataId1).ShouldBeTrue();
        s6f16[2][0][1][1].GetString().ShouldBe("NONE");
    }

    [Fact]
    public void MalformedEventMessages_ThrowFormatException()
    {
        var (_, _, handlers) = CreateContext();

        Should.Throw<FormatException>(() => handlers.HandleS2F33(SecsItem.U4(1)));
        Should.Throw<FormatException>(() => handlers.HandleS2F35(SecsItem.L(SecsItem.U4(1))));
        Should.Throw<FormatException>(() => handlers.HandleS2F37(SecsItem.L(SecsItem.U1(1), SecsItem.L())));
        Should.Throw<FormatException>(() => handlers.HandleS6F15(SecsItem.F8(1.5)));
    }
}
