namespace Kable.Gem.Tests.G2;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Kable.Gem.Limits;
using Kable.Gem.Models;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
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
        reply.Count.ShouldBe(2);
        reply[0].GetBytes()[0].ShouldBe((byte)0);
        reply[1].Count.ShouldBe(0);

        SecsItem query = manager.HandleS2F47(SecsItem.L(SecsItem.U4(100), SecsItem.U4(999)));
        query.Count.ShouldBe(2);

        query[0][0].GetU4().ShouldBe(100u);
        SecsItem vid100Attr = query[0][1];
        vid100Attr.Count.ShouldBe(4);
        vid100Attr[3].Count.ShouldBe(2);
        vid100Attr[3][0][0].GetBytes()[0].ShouldBe((byte)1);
        vid100Attr[3][0][1].GetF8().ShouldBe(10.0);
        vid100Attr[3][0][2].GetF8().ShouldBe(1.0);

        query[1][0].GetU4().ShouldBe(999u);
        query[1][1].Count.ShouldBe(0);

        SecsItem disableLimit1 = manager.HandleS2F45(SecsItem.L(
            SecsItem.U4(2),
            SecsItem.L(SecsItem.L(SecsItem.U4(100), SecsItem.L(SecsItem.L(SecsItem.B(1), SecsItem.L()))))));
        disableLimit1[0].GetBytes()[0].ShouldBe((byte)0);
        manager.GetLimits(100).ShouldHaveSingleItem();

        SecsItem clearAll = manager.HandleS2F45(SecsItem.L(SecsItem.U4(3), SecsItem.L()));
        clearAll[0].GetBytes()[0].ShouldBe((byte)0);
        manager.GetAllLimits().ShouldBeEmpty();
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
        reply[0].GetBytes()[0].ShouldBe((byte)1);
        reply[1].Count.ShouldBe(3);

        reply[1][0][0].GetU4().ShouldBe(100u);
        reply[1][0][1].GetBytes()[0].ShouldBe((byte)4);
        reply[1][0][2][0][1].GetBytes()[0].ShouldBe((byte)4);

        reply[1][1][0].GetU4().ShouldBe(999u);
        reply[1][1][1].GetBytes()[0].ShouldBe((byte)1);

        reply[1][2][0].GetU4().ShouldBe(100u);
        reply[1][2][1].GetBytes()[0].ShouldBe((byte)3);

        manager.GetAllLimits().ShouldBeEmpty();
    }

    [Fact]
    public void Evaluate_DetectsZoneCrossings_WithDeadbandHysteresisAndEvents()
    {
        var manager = new GemLimitsManager(defaultHysteresisDeadband: 0.5);
        manager.DefineLimit(new GemLimitDefinition(100, 1, SecsItem.F8(10.0), SecsItem.F8(1.0)));

        var observed = new List<GemLimitTransition>();
        manager.LimitTransitioned += (_, t) => observed.Add(t);

        var t1 = (manager.Evaluate(100, 5.0)).ShouldHaveSingleItem();
        t1.PreviousZone.ShouldBe(GemLimitZone.Undefined);
        t1.CurrentZone.ShouldBe(GemLimitZone.InLimits);

        (manager.Evaluate(100, 9.9)).ShouldBeEmpty();

        var t2 = (manager.Evaluate(100, 10.2)).ShouldHaveSingleItem();
        t2.PreviousZone.ShouldBe(GemLimitZone.InLimits);
        t2.CurrentZone.ShouldBe(GemLimitZone.AboveUpper);
        t2.CurrentValue.GetF8().ShouldBe(10.2);

        // Within hysteresis deadband (10.0 - 0.5 = 9.5): no chatter
        (manager.Evaluate(100, 9.7)).ShouldBeEmpty();

        var t3 = (manager.Evaluate(100, 9.5)).ShouldHaveSingleItem();
        t3.PreviousZone.ShouldBe(GemLimitZone.AboveUpper);
        t3.CurrentZone.ShouldBe(GemLimitZone.InLimits);

        var t4 = (manager.Evaluate(100, 0.8)).ShouldHaveSingleItem();
        t4.PreviousZone.ShouldBe(GemLimitZone.InLimits);
        t4.CurrentZone.ShouldBe(GemLimitZone.BelowLower);

        // Within hysteresis deadband (1.0 + 0.5 = 1.5): no chatter
        (manager.Evaluate(100, 1.3)).ShouldBeEmpty();

        var t5 = (manager.Evaluate(100, 1.5)).ShouldHaveSingleItem();
        t5.PreviousZone.ShouldBe(GemLimitZone.BelowLower);
        t5.CurrentZone.ShouldBe(GemLimitZone.InLimits);

        observed.Count.ShouldBe(5);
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
        s2f46.ShouldNotBeNull();
        s2f46[0].GetBytes()[0].ShouldBe((byte)0);

        var s2f47 = HsmsMessage.CreateData(0, 2, 47, true, 2, SecsItem.L());
        SecsItem? s2f48 = await manager.HandleMessageAsync(s2f47);
        s2f48.ShouldNotBeNull();
        s2f48.Items.ShouldHaveSingleItem();

        var bad = HsmsMessage.CreateData(0, 2, 45, true, 3, SecsItem.A("BAD"));
        await Should.ThrowAsync<FormatException>(() => manager.HandleMessageAsync(bad));
    }
}
