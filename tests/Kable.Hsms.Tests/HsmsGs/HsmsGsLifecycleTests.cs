namespace Kable.Hsms.Tests.HsmsGs;

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Exceptions;
using Kable.Hsms.HsmsGs;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Kable.Hsms.Tests.Secs1;
using Kable.Testing.Faults;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class HsmsGsLifecycleTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SeparateReq_ActiveOrPassive_CascadesTeardownAndFailsInFlightRequests(bool initiatorIsActive)
    {
        var (activeConn, passiveConn) = PairedPipeConnectionContext.CreatePair();
        await using var _ac = activeConn;
        await using var _pc = passiveConn;

        await using var active = new HsmsGsMultiplexer(activeConn, new HsmsGsOptions { Role = HsmsGsRole.Active });
        await using var passive = new HsmsGsMultiplexer(passiveConn, new HsmsGsOptions { Role = HsmsGsRole.Passive });

        ushort[] sessionIds = [1, 2, 3];
        var activeHandles = sessionIds.Select(active.GetOrAddSession).ToArray();
        var passiveHandles = sessionIds.Select(passive.GetOrAddSession).ToArray();

        var activeStateEvents = new ConcurrentQueue<(ushort SessionId, bool Selected)>();
        var passiveStateEvents = new ConcurrentQueue<(ushort SessionId, bool Selected)>();
        foreach (var h in activeHandles)
        {
            h.SelectedChanged += (_, s) => activeStateEvents.Enqueue((h.SessionId, s));
        }

        foreach (var h in passiveHandles)
        {
            h.SelectedChanged += (_, s) => passiveStateEvents.Enqueue((h.SessionId, s));
        }

        var separatedTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (initiatorIsActive)
        {
            passive.Separated += (_, r) => separatedTcs.TrySetResult(r);
        }
        else
        {
            active.Separated += (_, r) => separatedTcs.TrySetResult(r);
        }

        await active.StartAsync();
        await passive.StartAsync();
        await Task.WhenAll(activeHandles.Select(h => h.SelectAsync()));

        // Start in-flight primary requests on the receiving side that will never be replied to
        var targetHandles = initiatorIsActive ? passiveHandles : activeHandles;
        var inFlight = targetHandles.Select(h => h.SendPrimaryAsync(6, 11, SecsItem.U4(1))).ToArray();
        await Task.Delay(30);

        if (initiatorIsActive)
        {
            await active.SeparateAsync();
        }
        else
        {
            await passive.SeparateAsync();
        }

        await separatedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        foreach (var task in inFlight)
        {
            await Should.ThrowAsync<DeviceDisconnectedException>(() => task.WaitAsync(TimeSpan.FromSeconds(5)));
        }

        activeHandles.ShouldAllBe(h => !h.IsSelected);
        passiveHandles.ShouldAllBe(h => !h.IsSelected);
        active.HasSelectedSession.ShouldBeFalse();
        passive.HasSelectedSession.ShouldBeFalse();
        activeStateEvents.Count(e => !e.Selected).ShouldBe(3);
        passiveStateEvents.Count(e => !e.Selected).ShouldBe(3);
    }

    [Fact]
    public async Task LinktestAndT7NotSelectedTimeout_SemiE372_BehavesPerSpec()
    {
        var clock = new FakeTimeProvider();
        await using var context = new FaultInjectionConnectionContext();
        await using var mux = new HsmsGsMultiplexer(context, new HsmsGsOptions
        {
            Role = HsmsGsRole.Passive,
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            T6ControlTimeout = TimeSpan.FromSeconds(5),
            TimeProvider = clock
        });

        var errors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();
        mux.ProtocolError += (_, e) => errors.Enqueue(e);

        await mux.StartAsync();
        var s1 = mux.GetOrAddSession(1);

        // Linktest works even before any logical session is selected
        var linktestTask = mux.LinktestAsync();
        var ltReq = await ReadFrameAsync(context.PeerInput);
        ltReq.Header.SType.ShouldBe(HsmsSType.LinktestReq);
        await WriteFrameAsync(context, HsmsMessage.CreateLinktestResponse(ltReq.Header.SystemBytes, ltReq.Header.SessionId));
        await linktestTask;

        // Advance 9s -> still running
        clock.Advance(TimeSpan.FromSeconds(9));
        await Task.Delay(30);
        mux.IsRunning.ShouldBeTrue();

        // Select session 1 -> cancels T7
        await WriteFrameAsync(context, HsmsMessage.CreateSelectRequest(0xAA01, 1));
        var selRsp = await ReadFrameAsync(context.PeerInput);
        selRsp.Header.SType.ShouldBe(HsmsSType.SelectRsp);
        s1.IsSelected.ShouldBeTrue();

        clock.Advance(TimeSpan.FromSeconds(20));
        await Task.Delay(30);
        mux.IsRunning.ShouldBeTrue();

        // Deselect session 1 -> restarts T7 -> advancing T7 aborts multiplexer
        await WriteFrameAsync(context, HsmsMessage.CreateDeselectRequest(0xAA02, 1));
        var deselRsp = await ReadFrameAsync(context.PeerInput);
        deselRsp.Header.SType.ShouldBe(HsmsSType.DeselectRsp);
        s1.IsSelected.ShouldBeFalse();

        await Task.Delay(30);
        clock.Advance(TimeSpan.FromSeconds(10));
        await WaitUntilAsync(() => errors.Any(e => e.Kind == HsmsProtocolErrorKind.NotSelectedTimeoutT7));
        errors.ShouldContain(e => e.Kind == HsmsProtocolErrorKind.NotSelectedTimeoutT7);
    }

    [Fact]
    public async Task StalledPartialFrame_ExceedsT8_RaisesIntercharacterTimeoutAndTerminatesSessions()
    {
        var clock = new FakeTimeProvider();
        await using var context = new FaultInjectionConnectionContext();
        await using var mux = new HsmsGsMultiplexer(context, new HsmsGsOptions
        {
            Role = HsmsGsRole.Passive,
            T7NotSelectedTimeout = TimeSpan.FromSeconds(30),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(5),
            TimeProvider = clock
        });

        var errors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();
        mux.ProtocolError += (_, e) => errors.Enqueue(e);
        await mux.StartAsync();

        var s1 = mux.GetOrAddSession(1);
        await WriteFrameAsync(context, HsmsMessage.CreateSelectRequest(0xBB01, 1));
        _ = await ReadFrameAsync(context.PeerInput);
        s1.IsSelected.ShouldBeTrue();

        // Send only 6 bytes of a full HSMS frame, then stall past T8
        var writer = new System.Buffers.ArrayBufferWriter<byte>();
        new Kable.Hsms.Codecs.HsmsCodec().Encode(HsmsMessage.CreateData(1, 1, 1, true, 0xBB02, SecsItem.A("T8")), writer);
        await context.WriteInboundAsync(writer.WrittenSpan.Slice(0, 6).ToArray());

        await Task.Delay(30);
        clock.Advance(TimeSpan.FromSeconds(5));

        await WaitUntilAsync(() => errors.Any(e => e.Kind == HsmsProtocolErrorKind.IntercharacterTimeoutT8));
        errors.ShouldContain(e => e.Kind == HsmsProtocolErrorKind.IntercharacterTimeoutT8);
        await WaitUntilAsync(() => !s1.IsSelected);
        s1.IsSelected.ShouldBeFalse();
    }

    private static ValueTask WriteFrameAsync(FaultInjectionConnectionContext ctx, HsmsMessage msg)
    {
        var writer = new System.Buffers.ArrayBufferWriter<byte>();
        new Kable.Hsms.Codecs.HsmsCodec().Encode(msg, writer);
        return ctx.WriteInboundAsync(writer.WrittenSpan.ToArray());
    }

    private static async Task<HsmsMessage> ReadFrameAsync(System.IO.Pipelines.PipeReader reader)
    {
        var codec = new Kable.Hsms.Codecs.HsmsCodec();
        while (true)
        {
            var result = await reader.ReadAsync();
            var buffer = result.Buffer;
            if (codec.TryDecode(ref buffer, out var msg))
            {
                reader.AdvanceTo(buffer.Start);
                return msg;
            }

            reader.AdvanceTo(buffer.Start, buffer.End);
            if (result.IsCompleted)
            {
                throw new InvalidOperationException("Pipe completed before HSMS frame arrived.");
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        for (int i = 0; i < 80 && !predicate(); i++)
        {
            await Task.Delay(25);
        }
    }
}
