namespace Kable.Gem.Tests.G1;

using System;
using System.Collections.Generic;
using Kable.Gem.Data;
using Kable.Gem.Events;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Xunit;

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
        Assert.Equal((byte)4, unknownVid.GetBytes()[0]);
        Assert.Empty(events.GetReportVariableIds(10));

        // Valid define -> DRACK 0
        SecsItem defineOk = handlers.HandleS2F33(SecsItem.L(
            SecsItem.U4(2),
            SecsItem.L(
                SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(101), SecsItem.U4(201))),
                SecsItem.L(SecsItem.U4(11), SecsItem.L(SecsItem.U4(202))))));
        Assert.Equal((byte)0, defineOk.GetBytes()[0]);
        Assert.Equal<GemId>([101u, 201u], events.GetReportVariableIds(10));
        Assert.Equal<GemId>([202u], events.GetReportVariableIds(11));

        // Redefine existing RPTID under Overwrite policy -> DRACK 0, replaces VIDs
        SecsItem overwrite = handlers.HandleS2F33(SecsItem.L(
            SecsItem.U4(3),
            SecsItem.L(SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(101))))));
        Assert.Equal((byte)0, overwrite.GetBytes()[0]);
        Assert.Equal<GemId>([101u], events.GetReportVariableIds(10));

        // Duplicate RPTID within the same batch -> DRACK 3
        SecsItem dupInBatch = handlers.HandleS2F33(SecsItem.L(
            SecsItem.U4(30),
            SecsItem.L(
                SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(101))),
                SecsItem.L(SecsItem.U4(10), SecsItem.L(SecsItem.U4(201))))));
        Assert.Equal((byte)3, dupInBatch.GetBytes()[0]);

        // Delete single report 10 via empty VID list
        SecsItem delSingle = handlers.HandleS2F33(SecsItem.L(
            SecsItem.U4(4),
            SecsItem.L(SecsItem.L(SecsItem.U4(10), SecsItem.L()))));
        Assert.Equal((byte)0, delSingle.GetBytes()[0]);
        Assert.Empty(events.GetReportVariableIds(10));
        Assert.Equal<GemId>([202u], events.GetReportVariableIds(11));

        // Delete all reports via empty report list
        SecsItem delAll = handlers.HandleS2F33(SecsItem.L(SecsItem.U4(5), SecsItem.L()));
        Assert.Equal((byte)0, delAll.GetBytes()[0]);
        Assert.Empty(events.GetReportVariableIds(11));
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
        Assert.Equal((byte)4, badCeid.GetBytes()[0]);

        // Unknown RPTID -> LRACK 5
        SecsItem badRptid = handlers.HandleS2F35(SecsItem.L(
            SecsItem.U4(2),
            SecsItem.L(SecsItem.L(SecsItem.U4(1000), SecsItem.L(SecsItem.U4(888))))));
        Assert.Equal((byte)5, badRptid.GetBytes()[0]);

        // Valid link -> LRACK 0
        SecsItem linkOk = handlers.HandleS2F35(SecsItem.L(
            SecsItem.U4(3),
            SecsItem.L(SecsItem.L(SecsItem.U4(1000), SecsItem.L(SecsItem.U4(10))))));
        Assert.Equal((byte)0, linkOk.GetBytes()[0]);
        Assert.Equal<GemId>([10u], events.GetLinkedReportIds(1000));

        // Duplicate CEID within the same batch -> LRACK 3
        SecsItem dupInBatch = handlers.HandleS2F35(SecsItem.L(
            SecsItem.U4(4),
            SecsItem.L(
                SecsItem.L(SecsItem.U4(1000), SecsItem.L(SecsItem.U4(10))),
                SecsItem.L(SecsItem.U4(1000), SecsItem.L(SecsItem.U4(10))))));
        Assert.Equal((byte)3, dupInBatch.GetBytes()[0]);

        // Unlink single CEID
        SecsItem unlinkSingle = handlers.HandleS2F35(SecsItem.L(
            SecsItem.U4(5),
            SecsItem.L(SecsItem.L(SecsItem.U4(1000), SecsItem.L()))));
        Assert.Equal((byte)0, unlinkSingle.GetBytes()[0]);
        Assert.Empty(events.GetLinkedReportIds(1000));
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

        Assert.True(events.IsEventEnabled(1000));
        Assert.False(events.IsEventEnabled(1001));

        // Unknown CEID -> ERACK 1
        SecsItem unknownErack = handlers.HandleS2F37(SecsItem.L(SecsItem.Bool(true), SecsItem.L(SecsItem.U4(4040))));
        Assert.Equal((byte)1, unknownErack.GetBytes()[0]);

        // Enable all -> ERACK 0
        SecsItem enableAll = handlers.HandleS2F37(SecsItem.L(SecsItem.Bool(true), SecsItem.L()));
        Assert.Equal((byte)0, enableAll.GetBytes()[0]);
        Assert.True(events.IsEventEnabled(1001));

        // Disable specific -> ERACK 0
        SecsItem disableOne = handlers.HandleS2F37(SecsItem.L(SecsItem.Bool(false), SecsItem.L(SecsItem.U4(1001))));
        Assert.Equal((byte)0, disableOne.GetBytes()[0]);
        Assert.False(events.IsEventEnabled(1001));

        // BuildEventReportBody with DVID overrides
        var overrides = new Dictionary<GemId, SecsItem>
        {
            [201] = SecsItem.A("LOT-99"),
            [202] = SecsItem.U1(12)
        };
        SecsItem s6f11 = events.BuildEventReportBody(1000, overrides);
        Assert.Equal(3, s6f11.Count);
        uint dataId1 = s6f11[0].GetU4();
        Assert.Equal((uint)1000, s6f11[1].GetU4());
        Assert.Single(s6f11[2].Items);
        SecsItem rpt = s6f11[2][0];
        Assert.Equal((uint)10, rpt[0].GetU4());
        Assert.Equal(350.5, rpt[1][0].GetF8());
        Assert.Equal("LOT-99", rpt[1][1].GetString());
        Assert.Equal((byte)12, rpt[1][2].GetU1());

        // S6F15 Event Report Request increments DATAID and uses registry defaults
        SecsItem s6f16 = handlers.HandleS6F15(SecsItem.U4(1000));
        Assert.True(s6f16[0].GetU4() > dataId1);
        Assert.Equal("NONE", s6f16[2][0][1][1].GetString());
    }

    [Fact]
    public void MalformedEventMessages_ThrowFormatException()
    {
        var (_, _, handlers) = CreateContext();

        Assert.Throws<FormatException>(() => handlers.HandleS2F33(SecsItem.U4(1)));
        Assert.Throws<FormatException>(() => handlers.HandleS2F35(SecsItem.L(SecsItem.U4(1))));
        Assert.Throws<FormatException>(() => handlers.HandleS2F37(SecsItem.L(SecsItem.U1(1), SecsItem.L())));
        Assert.Throws<FormatException>(() => handlers.HandleS6F15(SecsItem.F8(1.5)));
    }
}
