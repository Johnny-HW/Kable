namespace Kable.Gem.Tests.Trace;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Data;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Gem.Trace;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemTraceManagerTests
{
    private static (
        FakeTimeProvider Clock,
        GemVariableRegistry Vars,
        GemClockService ClockService,
        List<SecsItem> SentS6F1Bodies,
        GemTraceManager Manager,
        GemTraceHandlers Handlers) CreateContext(GemClockFormat clockFormat = GemClockFormat.Format16)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 1, 2, 3, 450, TimeSpan.Zero));
        var options = new GemOptions
        {
            TimeProvider = clock,
            Dialect = new GemDialectOptions { ClockFormat = clockFormat }
        };
        var clockService = new GemClockService(options);
        var vars = new GemVariableRegistry(options, clockService: clockService);
        vars.RegisterSvid(100, "Temp", SecsItem.F8(350.0), "C");
        vars.RegisterSvid(101, "Pressure", SecsItem.U4(10), "Torr");
        vars.RegisterDvid(200, "LotId", SecsItemFormat.Ascii, defaultValue: SecsItem.A("L1"));

        var sent = new List<SecsItem>();
        var manager = new GemTraceManager(
            vars,
            clockService,
            (stream, function, body, _, _) =>
            {
                if (stream == 6 && function == 1 && body is not null)
                {
                    lock (sent)
                    {
                        sent.Add(body);
                    }
                }

                return Task.FromResult(true);
            },
            options.Dialect,
            clock);
        var handlers = new GemTraceHandlers(manager);
        return (clock, vars, clockService, sent, manager, handlers);
    }

    [Theory]
    [InlineData("000001", 2u, 1u, new uint[] { 100u }, 2, 256, GemTraceAck.Ok)]
    [InlineData("00000100", 2u, 1u, new uint[] { 100u, 101u }, 2, 1, GemTraceAck.TooManySvids)]
    [InlineData("000000", 2u, 1u, new uint[] { 100u }, 2, 256, GemTraceAck.InvalidPeriod)]
    [InlineData("250000", 2u, 1u, new uint[] { 100u }, 2, 256, GemTraceAck.InvalidPeriod)]
    [InlineData("INVALID", 2u, 1u, new uint[] { 100u }, 2, 256, GemTraceAck.InvalidPeriod)]
    [InlineData("000001", 2u, 1u, new uint[] { 9999u }, 2, 256, GemTraceAck.UnknownSvid)]
    [InlineData("000001", 2u, 1u, new uint[] { 200u }, 2, 256, GemTraceAck.UnknownSvid)]
    [InlineData("000001", 2u, 0u, new uint[] { 100u }, 2, 256, GemTraceAck.InvalidRepgsz)]
    [InlineData("000001", 2u, 3u, new uint[] { 100u }, 2, 256, GemTraceAck.InvalidRepgsz)]
    public async Task S2F23_ValidationMatrix_ReturnsExpectedTiaack(
        string dsper,
        uint totsmp,
        uint repgsz,
        uint[] svids,
        int maxTraces,
        int maxSvids,
        GemTraceAck expectedAck)
    {
        var (_, _, _, _, manager, handlers) = CreateContext();
        await using (manager)
        {
            manager.MaxActiveTraces = maxTraces;
            manager.MaxSvidsPerTrace = maxSvids;

            SecsItem[] svItems = Array.ConvertAll(svids, static id => SecsItem.U4(id));
            SecsItem s2f24 = handlers.HandleS2F23(SecsItem.L(
                SecsItem.U4(1),
                SecsItem.A(dsper),
                SecsItem.U4(totsmp),
                SecsItem.U4(repgsz),
                SecsItem.L(svItems)));

            s2f24.GetBytes()[0].ShouldBe((byte)expectedAck);
        }
    }

    [Fact]
    public async Task S2F23_TooManyTracesAndNegativeRepgsz_ReturnExpectedTiaack()
    {
        var (_, _, _, _, manager, handlers) = CreateContext();
        await using (manager)
        {
            manager.MaxActiveTraces = 1;

            SecsItem first = handlers.HandleS2F23(SecsItem.L(
                SecsItem.U4(1), SecsItem.A("000001"), SecsItem.U4(5), SecsItem.U4(1), SecsItem.L(SecsItem.U4(100))));
            first.GetBytes()[0].ShouldBe((byte)GemTraceAck.Ok);

            // Distinct TRID exceeds MaxActiveTraces -> TooManyTraces (2)
            SecsItem second = handlers.HandleS2F23(SecsItem.L(
                SecsItem.U4(2), SecsItem.A("000001"), SecsItem.U4(5), SecsItem.U4(1), SecsItem.L(SecsItem.U4(100))));
            second.GetBytes()[0].ShouldBe((byte)GemTraceAck.TooManyTraces);

            // Replacing existing TRID=1 is allowed even at MaxActiveTraces
            SecsItem replace = handlers.HandleS2F23(SecsItem.L(
                SecsItem.U4(1), SecsItem.A("000002"), SecsItem.U4(4), SecsItem.U4(1), SecsItem.L(SecsItem.U4(100))));
            replace.GetBytes()[0].ShouldBe((byte)GemTraceAck.Ok);

            // Negative signed REPGSZ -> InvalidRepgsz (5)
            SecsItem negRepgsz = handlers.HandleS2F23(SecsItem.L(
                SecsItem.U4(3), SecsItem.A("000001"), SecsItem.U4(2), SecsItem.I4(-1), SecsItem.L(SecsItem.U4(100))));
            negRepgsz.GetBytes()[0].ShouldBe((byte)GemTraceAck.InvalidRepgsz);
        }
    }

    [Theory]
    [InlineData(3u, 1u, GemClockFormat.Format16, 16, new uint[] { 1u, 2u, 3u }, new int[] { 2, 2, 2 })]
    [InlineData(4u, 2u, GemClockFormat.Format12, 12, new uint[] { 2u, 4u }, new int[] { 4, 4 })]
    [InlineData(5u, 2u, GemClockFormat.Format16, 16, new uint[] { 2u, 4u, 5u }, new int[] { 4, 4, 2 })]
    public async Task TraceLoop_PeriodicSamplingGroupingAndClockFormat_EmitsExpectedS6F1(
        uint totsmp,
        uint repgsz,
        GemClockFormat clockFormat,
        int expectedStimeLength,
        uint[] expectedSmplns,
        int[] expectedValueCounts)
    {
        var (clock, vars, _, sent, manager, handlers) = CreateContext(clockFormat);
        await using (manager)
        {
            uint counter = 0;
            vars.RegisterSvid(101, "Counter", SecsItemFormat.U4, () => SecsItem.U4(++counter));

            SecsItem ack = handlers.HandleS2F23(SecsItem.L(
                SecsItem.U4(7),
                SecsItem.A("00000050"),
                SecsItem.U4(totsmp),
                SecsItem.U4(repgsz),
                SecsItem.L(SecsItem.U4(100), SecsItem.U4(101))));
            ack.GetBytes()[0].ShouldBe((byte)GemTraceAck.Ok);
            manager.ActiveTraceCount.ShouldBe(1);

            for (uint i = 0; i < totsmp; i++)
            {
                clock.Advance(TimeSpan.FromMilliseconds(500));
                await Task.Yield();
            }

            SpinWait.SpinUntil(() => manager.ActiveTraceCount == 0, TimeSpan.FromSeconds(2));
            manager.ActiveTraceCount.ShouldBe(0);
            sent.Count.ShouldBe(expectedSmplns.Length);

            for (int i = 0; i < sent.Count; i++)
            {
                SecsItem s6f1 = sent[i];
                s6f1.Count.ShouldBe(4);
                s6f1[0].GetU4().ShouldBe(7u);
                s6f1[1].GetU4().ShouldBe(expectedSmplns[i]);
                s6f1[2].GetString().Length.ShouldBe(expectedStimeLength);
                s6f1[3].Count.ShouldBe(expectedValueCounts[i]);
            }
        }
    }

    [Fact]
    public async Task TotsmpZero_CancelsActiveTrace_AndStopAllLeavesZeroActiveTraces()
    {
        var (clock, _, _, sent, manager, handlers) = CreateContext();
        await using (manager)
        {
            (handlers.HandleS2F23(SecsItem.L(
                SecsItem.U4(10), SecsItem.A("000001"), SecsItem.U4(10), SecsItem.U4(1), SecsItem.L(SecsItem.U4(100)))).GetBytes()[0]).ShouldBe((byte)GemTraceAck.Ok);

            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
            sent.ShouldHaveSingleItem();

            // TOTSMP == 0 with zero DSPER/REPGSZ/empty SVIDs cancels trace 10
            SecsItem cancelAck = handlers.HandleS2F23(SecsItem.L(
                SecsItem.U4(10), SecsItem.A("000000"), SecsItem.U4(0), SecsItem.U4(0), SecsItem.L()));
            cancelAck.GetBytes()[0].ShouldBe((byte)GemTraceAck.Ok);
            manager.ActiveTraceCount.ShouldBe(0);

            clock.Advance(TimeSpan.FromSeconds(5));
            await Task.Yield();
            sent.ShouldHaveSingleItem();

            // Start another trace and verify StopAllAsync cancels cleanly
            (handlers.HandleS2F23(SecsItem.L(
                SecsItem.U4(11), SecsItem.A("000001"), SecsItem.U4(10), SecsItem.U4(1), SecsItem.L(SecsItem.U4(100)))).GetBytes()[0]).ShouldBe((byte)GemTraceAck.Ok);
            manager.ActiveTraceCount.ShouldBe(1);

            await manager.StopAllAsync();
            manager.ActiveTraceCount.ShouldBe(0);
        }
    }
}
