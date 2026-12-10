namespace Kable.Gem.Tests.G2;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Kable.Gem.Limits;
using Kable.Gem.Models;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Xunit;

public sealed class GemLimitsManagerTests
{
    [Fact]
    public void S2F45_And_S2F47_DefineQueryAndClearLimits()
    {
        var manager = new GemLimitsManager();

        SecsItem define = SecsItem.L(
            SecsItem.U4(1),
            SecsItem.L(
                SecsItem.L(
                    SecsItem.U4(100),
                    SecsItem.L(
                        SecsItem.L(
                            SecsItem.B(1),
                            SecsItem.L(SecsItem.F8(10.0), SecsItem.F8(1.0))),
                        SecsItem.L(
                            SecsItem.B(2),
                            SecsItem.L(SecsItem.F8(20.0), SecsItem.F8(0.0)))))));

        SecsItem reply = manager.HandleS2F45(define);
        Assert.Equal(2, reply.Count);
        Assert.Equal((byte)0, reply[0].GetBytes()[0]);
        Assert.Equal(0, reply[1].Count);

        SecsItem query = manager.HandleS2F47(SecsItem.L(SecsItem.U4(100), SecsItem.U4(999)));
        Assert.Equal(2, query.Count);

        Assert.Equal(100u, query[0][0].GetU4());
        SecsItem vid100Attr = query[0][1];
        Assert.Equal(4, vid100Attr.Count);
        Assert.Equal(2, vid100Attr[3].Count);
        Assert.Equal((byte)1, vid100Attr[3][0][0].GetBytes()[0]);
        Assert.Equal(10.0, vid100Attr[3][0][1].GetF8());
        Assert.Equal(1.0, vid100Attr[3][0][2].GetF8());

        Assert.Equal(999u, query[1][0].GetU4());
        Assert.Equal(0, query[1][1].Count);

        SecsItem disableLimit1 = manager.HandleS2F45(SecsItem.L(
            SecsItem.U4(2),
            SecsItem.L(SecsItem.L(SecsItem.U4(100), SecsItem.L(SecsItem.L(SecsItem.B(1), SecsItem.L()))))));
        Assert.Equal((byte)0, disableLimit1[0].GetBytes()[0]);
        Assert.Single(manager.GetLimits(100));

        SecsItem clearAll = manager.HandleS2F45(SecsItem.L(SecsItem.U4(3), SecsItem.L()));
        Assert.Equal((byte)0, clearAll[0].GetBytes()[0]);
        Assert.Empty(manager.GetAllLimits());
    }

    [Fact]
    public void S2F45_ValidationErrors_ReturnVlaack1WithLvackAndLimitAck()
    {
        var validVids = new HashSet<GemId> { 100, 101 };
        var manager = new GemLimitsManager(isValidVariableId: vid => validVids.Contains(vid));

        SecsItem badRange = SecsItem.L(
            SecsItem.U4(1),
            SecsItem.L(
                SecsItem.L(
                    SecsItem.U4(100),
                    SecsItem.L(SecsItem.L(SecsItem.B(1), SecsItem.L(SecsItem.F8(5.0), SecsItem.F8(10.0))))),
                SecsItem.L(
                    SecsItem.U4(999),
                    SecsItem.L(SecsItem.L(SecsItem.B(1), SecsItem.L(SecsItem.F8(10.0), SecsItem.F8(1.0))))),
                SecsItem.L(
                    SecsItem.U4(100),
                    SecsItem.L())));

        SecsItem reply = manager.HandleS2F45(badRange);
        Assert.Equal((byte)1, reply[0].GetBytes()[0]);
        Assert.Equal(3, reply[1].Count);

        Assert.Equal(100u, reply[1][0][0].GetU4());
        Assert.Equal((byte)4, reply[1][0][1].GetBytes()[0]);
        Assert.Equal((byte)4, reply[1][0][2][0][1].GetBytes()[0]);

        Assert.Equal(999u, reply[1][1][0].GetU4());
        Assert.Equal((byte)1, reply[1][1][1].GetBytes()[0]);

        Assert.Equal(100u, reply[1][2][0].GetU4());
        Assert.Equal((byte)3, reply[1][2][1].GetBytes()[0]);

        Assert.Empty(manager.GetAllLimits());
    }

    [Fact]
    public void Evaluate_DetectsZoneCrossings_WithDeadbandHysteresisAndEvents()
    {
        var manager = new GemLimitsManager(defaultHysteresisDeadband: 0.5);
        manager.DefineLimit(new GemLimitDefinition(100, 1, SecsItem.F8(10.0), SecsItem.F8(1.0)));

        var observed = new List<GemLimitTransition>();
        manager.LimitTransitioned += (_, t) => observed.Add(t);

        var t1 = Assert.Single(manager.Evaluate(100, 5.0));
        Assert.Equal(GemLimitZone.Undefined, t1.PreviousZone);
        Assert.Equal(GemLimitZone.InLimits, t1.CurrentZone);

        Assert.Empty(manager.Evaluate(100, 9.9));

        var t2 = Assert.Single(manager.Evaluate(100, 10.2));
        Assert.Equal(GemLimitZone.InLimits, t2.PreviousZone);
        Assert.Equal(GemLimitZone.AboveUpper, t2.CurrentZone);
        Assert.Equal(10.2, t2.CurrentValue.GetF8());

        // Within hysteresis deadband (10.0 - 0.5 = 9.5): no chatter
        Assert.Empty(manager.Evaluate(100, 9.7));

        var t3 = Assert.Single(manager.Evaluate(100, 9.5));
        Assert.Equal(GemLimitZone.AboveUpper, t3.PreviousZone);
        Assert.Equal(GemLimitZone.InLimits, t3.CurrentZone);

        var t4 = Assert.Single(manager.Evaluate(100, 0.8));
        Assert.Equal(GemLimitZone.InLimits, t4.PreviousZone);
        Assert.Equal(GemLimitZone.BelowLower, t4.CurrentZone);

        // Within hysteresis deadband (1.0 + 0.5 = 1.5): no chatter
        Assert.Empty(manager.Evaluate(100, 1.3));

        var t5 = Assert.Single(manager.Evaluate(100, 1.5));
        Assert.Equal(GemLimitZone.BelowLower, t5.PreviousZone);
        Assert.Equal(GemLimitZone.InLimits, t5.CurrentZone);

        Assert.Equal(5, observed.Count);
    }

    [Fact]
    public async Task HandleMessageAsync_DispatchesS2F45AndS2F47_AndThrowsOnMalformedBody()
    {
        var manager = new GemLimitsManager();

        var s2f45 = HsmsMessage.CreateData(
            0,
            2,
            45,
            true,
            1,
            SecsItem.L(
                SecsItem.U4(1),
                SecsItem.L(SecsItem.L(SecsItem.U4(50), SecsItem.L(SecsItem.L(SecsItem.B(1), SecsItem.L(SecsItem.F8(100), SecsItem.F8(0))))))));

        SecsItem? s2f46 = await manager.HandleMessageAsync(s2f45);
        Assert.NotNull(s2f46);
        Assert.Equal((byte)0, s2f46[0].GetBytes()[0]);

        var s2f47 = HsmsMessage.CreateData(0, 2, 47, true, 2, SecsItem.L());
        SecsItem? s2f48 = await manager.HandleMessageAsync(s2f47);
        Assert.NotNull(s2f48);
        Assert.Single(s2f48.Items);

        var bad = HsmsMessage.CreateData(0, 2, 45, true, 3, SecsItem.A("BAD"));
        await Assert.ThrowsAsync<FormatException>(() => manager.HandleMessageAsync(bad));
    }
}
