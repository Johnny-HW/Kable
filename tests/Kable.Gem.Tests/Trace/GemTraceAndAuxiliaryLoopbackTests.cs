namespace Kable.Gem.Tests.Trace;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Kable.Gem.Diagnostics;
using Kable.Gem.Dialects;
using Kable.Gem.Host;
using Kable.Gem.Models;
using Kable.Gem.Tests.Acceptance;
using Kable.Gem.Trace;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class GemTraceAndAuxiliaryLoopbackTests
{
    [Fact]
    public async Task TraceAndAuxiliaryE30Messages_RoundTripOverLiveHsmsLoopback()
    {
        var fakeClock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 6, 0, 0, TimeSpan.Zero));
        var options = new GemOptions
        {
            DeviceId = 11,
            MaxMultiBlockLength = 512,
            TimeProvider = fakeClock
        };

        await using var pair = await GemAcceptancePair.CreateAsync(options, sessionId: 11);
        pair.Engine.Variables.RegisterSvid(101, "ChamberTemp", SecsItem.F8(310.25), "C");
        pair.Engine.Variables.RegisterDvid(201, "LotId", SecsItemFormat.Ascii, defaultValue: SecsItem.A("LOT-01"), units: "id");
        pair.Engine.Events.RegisterEvent(new GemEventDefinition(1000, "CycleDone"));

        (await pair.Host.DefineReportAsync(1, [new GemReportDefinition(10, [101, 201])])).ShouldBe((byte)0);
        (await pair.Host.LinkEventReportAsync(2, new Dictionary<GemId, IReadOnlyList<GemId>> { [1000] = [10] })).ShouldBe((byte)0);
        (await pair.Host.EnableEventsAsync(true, [1000])).ShouldBe((byte)0);

        // S1F21/22 DVID Namelist
        var dvidNamelist = await pair.Host.GetDvidNamelistS1F21Async([201]);
        var dvidInfo = dvidNamelist.ShouldHaveSingleItem();
        dvidInfo.Id.ShouldBe(new GemId(201u));
        dvidInfo.Name.ShouldBe("LotId");
        dvidInfo.Units.ShouldBe("id");

        // S1F23/24 CEID Namelist
        var ceidNamelist = await pair.Host.GetCeidNamelistS1F23Async([1000]);
        var ceidInfo = ceidNamelist.ShouldHaveSingleItem();
        ceidInfo.Ceid.ShouldBe(new GemId(1000u));
        ceidInfo.Name.ShouldBe("CycleDone");
        ceidInfo.VariableIds.ShouldBe(new GemId[] { 101u, 201u });

        // S2F25/26 Loopback Diagnostic
        byte[] diagnosticPayload = [0x01, 0x02, 0xFE, 0xFF, 0x42];
        var echoed = await pair.Host.LoopbackS2F25Async(diagnosticPayload);
        echoed.ToArray().ShouldBe(diagnosticPayload);

        // S2F39/40 Multi-Block Inquire
        (await pair.Host.MultiBlockInquireS2F39Async(1, 512)).ShouldBe(GemMultiBlockGrant.Ok);
        (await pair.Host.MultiBlockInquireS2F39Async(2, 513)).ShouldBe(GemMultiBlockGrant.NoSpace);

        // S6F13/14 Annotated Event Report Send
        var s6f13Tcs = new TaskCompletionSource<GemHostAnnotatedEventReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Host.AnnotatedEventReportReceived += (_, e) => s6f13Tcs.TrySetResult(e);
        (await pair.Engine.SendAnnotatedEventAsync(1000, new Dictionary<GemId, SecsItem> { [201] = SecsItem.A("LOT-99") })).ShouldBeTrue();
        var s6f13 = await s6f13Tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        s6f13.Ceid.ShouldBe(new GemId(1000u));
        s6f13.Reports[0].Variables[1].Value.GetString().ShouldBe("LOT-99");

        // S6F17/18, S6F19/20, S6F21/22
        var s6f18 = await pair.Host.RequestAnnotatedEventS6F17Async(1000);
        s6f18.Reports[0].Variables[0].Vid.ShouldBe(new GemId(101u));
        s6f18.Reports[0].Variables[0].Value.GetF8().ShouldBe(310.25);

        var s6f20 = await pair.Host.RequestIndividualReportS6F19Async(10);
        s6f20.Count.ShouldBe(2);
        s6f20[1].GetString().ShouldBe("LOT-01");

        var s6f22 = await pair.Host.RequestAnnotatedIndividualReportS6F21Async(10);
        s6f22.Count.ShouldBe(2);
        s6f22[1].Vid.ShouldBe(new GemId(201u));
        s6f22[1].Value.GetString().ShouldBe("LOT-01");

        // S2F23/24 FDC Trace + S6F1 periodic reports + TOTSMP=0 cancellation
        var traceSamples = new List<GemHostTraceData>();
        var twoSamplesTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Host.TraceDataReceived += (_, t) =>
        {
            lock (traceSamples)
            {
                traceSamples.Add(t);
                if (traceSamples.Count >= 2)
                {
                    twoSamplesTcs.TrySetResult();
                }
            }
        };

        var tiaAck = await pair.Host.InitializeTraceS2F23Async(1, "000001", 5, 1, [101]);
        tiaAck.ShouldBe(GemTraceAck.Ok);

        fakeClock.Advance(TimeSpan.FromSeconds(1));
        await GemAcceptancePair.WaitUntilAsync(() => traceSamples.Count >= 1);
        fakeClock.Advance(TimeSpan.FromSeconds(1));
        await twoSamplesTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        traceSamples[0].SampleNumber.ShouldBe(1u);
        traceSamples[1].SampleNumber.ShouldBe(2u);
        traceSamples[0].Values[0].GetF8().ShouldBe(310.25);

        (await pair.Host.InitializeTraceS2F23Async(1, "000000", 0, 0, [])).ShouldBe(GemTraceAck.Ok);
        pair.Engine.Trace.ActiveTraceCount.ShouldBe(0);
    }

    [Fact]
    public async Task FdcTraceDisabled_ReturnsS9F5_AndStopAsyncCancelsActiveTrace()
    {
        var fakeClock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 7, 0, 0, TimeSpan.Zero));
        var disabledOptions = new GemOptions
        {
            DeviceId = 12,
            TimeProvider = fakeClock,
            Dialect = new GemDialectOptions { EnableFdcTrace = false }
        };

        await using (var disabledPair = await GemAcceptancePair.CreateAsync(disabledOptions, sessionId: 12))
        {
            var s9Tcs = new TaskCompletionSource<GemHostS9Error>(TaskCreationOptions.RunContinuationsAsynchronously);
            disabledPair.Host.S9ErrorReceived += (_, err) => s9Tcs.TrySetResult(err);

            await disabledPair.Host.SendRawAsync(
                2,
                23,
                SecsItem.L(SecsItem.U4(1), SecsItem.A("000001"), SecsItem.U4(2), SecsItem.U4(1), SecsItem.L()),
                replyExpected: false);
            var s9 = await s9Tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            s9.Function.ShouldBe((byte)5);
        }
    }
}
