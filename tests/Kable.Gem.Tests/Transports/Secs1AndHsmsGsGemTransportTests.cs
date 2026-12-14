namespace Kable.Gem.Tests.Transports;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Gem;
using Kable.Gem.Abstractions;
using Kable.Gem.Host;
using Kable.Gem.Models;
using Kable.Gem.States;
using Kable.Gem.Tests.Acceptance;
using Kable.Gem.Trace;
using Kable.Gem.Transports;
using Kable.Hsms;
using Kable.Hsms.HsmsGs;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs1;
using Kable.Hsms.Secs2;
using Kable.Testing.Faults;
using Microsoft.Extensions.Time.Testing;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class Secs1AndHsmsGsGemTransportTests
{
    public enum GemTransportKind { Secs1 = 0, HsmsGs = 1 }

    [Theory]
    [InlineData(GemTransportKind.Secs1)]
    [InlineData(GemTransportKind.HsmsGs)]
    public async Task LiveGemEngine_HandlesS1F13_S1F3_S2F23TraceAndS2F25Loopback(GemTransportKind kind)
    {
        var fakeClock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero));
        await using var harness = await CreateTransportPairAsync(kind, deviceId: 15, fakeClock);
        await using var engine = new GemEngine(
            harness.EquipmentTransport,
            new GemOptions { DeviceId = 15, ModelName = $"EQ-{kind}", SoftwareRevision = "4.0.0", TimeProvider = fakeClock },
            ownsTransport: false);
        engine.Variables.RegisterSvid(101, "Temp", SecsItem.F8(325.5), "C");
        await using var host = new GemHostSimulator(new GemTransportHostClientAdapter(harness.HostTransport), ownsClient: false);

        await engine.StartAsync();
        await host.ConnectAsync();
        await GemAcceptancePair.WaitUntilAsync(() => engine.State.IsCommunicating);
        engine.State.CommState.ShouldBe(GemCommState.Communicating);

        var comm = await host.EstablishCommAsync();
        comm.Accepted.ShouldBeTrue();
        comm.ModelName.ShouldBe($"EQ-{kind}");

        var temp = (await host.RequestStatusVariablesAsync([101])).ShouldHaveSingleItem();
        temp.GetF8().ShouldBe(325.5);

        byte[] payload = [0x11, 0x22, 0xAA, 0xFF];
        ((await host.LoopbackS2F25Async(payload)).ToArray()).ShouldBe(payload);

        var traceSamples = new List<GemHostTraceData>();
        int traceCount = 0;
        var twoSamples = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.TraceDataReceived += (_, trace) =>
        {
            lock (traceSamples)
            {
                traceSamples.Add(trace);
                Volatile.Write(ref traceCount, traceSamples.Count);
                if (traceSamples.Count >= 2)
                {
                    twoSamples.TrySetResult();
                }
            }
        };

        (await host.InitializeTraceS2F23Async(1, "000001", 4, 1, [101])).ShouldBe(GemTraceAck.Ok);
        fakeClock.Advance(TimeSpan.FromSeconds(1));
        await GemAcceptancePair.WaitUntilAsync(() => Volatile.Read(ref traceCount) >= 1);
        fakeClock.Advance(TimeSpan.FromSeconds(1));
        await twoSamples.Task.WaitAsync(TimeSpan.FromSeconds(5));

        traceSamples[0].SampleNumber.ShouldBe(1u);
        traceSamples[1].SampleNumber.ShouldBe(2u);
        traceSamples[0].Values[0].GetF8().ShouldBe(325.5);

        (await host.InitializeTraceS2F23Async(1, "000000", 0, 0, [])).ShouldBe(GemTraceAck.Ok);
        engine.Trace.ActiveTraceCount.ShouldBe(0);
    }

    [Fact]
    public async Task HsmsGsGemTransport_TwoLogicalSessionsOnOneMultiplexer_OperateConcurrentlyWithoutCrossTalk()
    {
        var fakeClock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero));
        await using var eqConn = new FaultInjectionConnectionContext();
        await using var hostConn = new PeerFaultConnectionContext(eqConn);

        await using var eqMux = new HsmsGsMultiplexer(eqConn, new HsmsGsOptions { Role = HsmsGsRole.Passive, T3ReplyTimeout = TimeSpan.FromSeconds(5) });
        await using var hostMux = new HsmsGsMultiplexer(hostConn, new HsmsGsOptions { Role = HsmsGsRole.Active, T3ReplyTimeout = TimeSpan.FromSeconds(5) });

        await using var eqTransport10 = new HsmsGsGemTransport(eqMux.GetOrAddSession(10), HsmsGsRole.Passive);
        await using var eqTransport20 = new HsmsGsGemTransport(eqMux.GetOrAddSession(20), HsmsGsRole.Passive);
        await using var hostTransport10 = new HsmsGsGemTransport(hostMux.GetOrAddSession(10), HsmsGsRole.Active);
        await using var hostTransport20 = new HsmsGsGemTransport(hostMux.GetOrAddSession(20), HsmsGsRole.Active);
        await using var engine10 = CreateChamberEngine(eqTransport10, 10, 10.5, fakeClock);
        await using var engine20 = CreateChamberEngine(eqTransport20, 20, 20.5, fakeClock);
        await using var host10 = new GemHostSimulator(new GemTransportHostClientAdapter(hostTransport10));
        await using var host20 = new GemHostSimulator(new GemTransportHostClientAdapter(hostTransport20));

        await eqMux.StartAsync();
        await hostMux.StartAsync();
        await Task.WhenAll(engine10.StartAsync(), engine20.StartAsync());
        await Task.WhenAll(host10.ConnectAsync(), host20.ConnectAsync());

        await GemAcceptancePair.WaitUntilAsync(() => engine10.State.IsCommunicating && engine20.State.IsCommunicating);
        ((await host10.EstablishCommAsync()).ModelName).ShouldBe("CHAMBER-10");
        ((await host20.EstablishCommAsync()).ModelName).ShouldBe("CHAMBER-20");
        ((await host10.RequestStatusVariablesAsync([101]))[0].GetF8()).ShouldBe(10.5);
        ((await host20.RequestStatusVariablesAsync([101]))[0].GetF8()).ShouldBe(20.5);

        var traces10 = new ConcurrentQueue<GemHostTraceData>();
        var traces20 = new ConcurrentQueue<GemHostTraceData>();
        host10.TraceDataReceived += (_, t) => traces10.Enqueue(t);
        host20.TraceDataReceived += (_, t) => traces20.Enqueue(t);
        (await host10.InitializeTraceS2F23Async(1, "000001", 2, 1, [101])).ShouldBe(GemTraceAck.Ok);
        (await host20.InitializeTraceS2F23Async(1, "000001", 2, 1, [101])).ShouldBe(GemTraceAck.Ok);
        fakeClock.Advance(TimeSpan.FromSeconds(1));
        await GemAcceptancePair.WaitUntilAsync(() => !traces10.IsEmpty && !traces20.IsEmpty);
        (traces10.TryDequeue(out var t10) && t10.Values[0].GetF8() == 10.5).ShouldBeTrue();
        (traces20.TryDequeue(out var t20) && t20.Values[0].GetF8() == 20.5).ShouldBeTrue();

        ((await host10.LoopbackS2F25Async(new byte[] { 0x10, 0x01 })).ToArray()).ShouldBe([0x10, 0x01]);
        ((await host20.LoopbackS2F25Async(new byte[] { 0x20, 0x02 })).ToArray()).ShouldBe([0x20, 0x02]);

        await host10.DisconnectAsync();
        hostTransport10.IsSelected.ShouldBeFalse();
        eqTransport10.IsSelected.ShouldBeFalse();
        hostTransport20.IsSelected.ShouldBeTrue();
        eqTransport20.IsSelected.ShouldBeTrue();
        ((await host20.RequestStatusVariablesAsync([101]))[0].GetF8()).ShouldBe(20.5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Secs1GemTransport_OwnsSessionFlag_ControlsUnderlyingSessionDisposal(bool ownsSession)
    {
        await using var eqConn = new FaultInjectionConnectionContext();
        await using var session = new Secs1Session(eqConn, new Secs1Options { DeviceId = 5, IsMaster = false });
        var selectedEvents = new ConcurrentQueue<bool>();

        await using (var transport = new Secs1GemTransport(session, ownsSession))
        {
            transport.SelectedChanged += (_, selected) => selectedEvents.Enqueue(selected);
            await transport.StartAsync();
            transport.IsSelected.ShouldBeTrue();
        }

        selectedEvents.ToArray().ShouldBe([true, false]);
        if (ownsSession)
        {
            session.IsRunning.ShouldBeFalse();
            await Should.ThrowAsync<ObjectDisposedException>(() => session.StartAsync());
        }
        else
        {
            session.IsRunning.ShouldBeTrue();
            await session.StopAsync();
            session.IsRunning.ShouldBeFalse();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HsmsGsGemTransport_OwnsHandleFlag_ControlsDeselectOnDispose(bool ownsHandle)
    {
        await using var activeConn = new FaultInjectionConnectionContext();
        await using var passiveConn = new PeerFaultConnectionContext(activeConn);
        await using var activeMux = new HsmsGsMultiplexer(activeConn, new HsmsGsOptions { Role = HsmsGsRole.Active });
        await using var passiveMux = new HsmsGsMultiplexer(passiveConn, new HsmsGsOptions { Role = HsmsGsRole.Passive });
        await activeMux.StartAsync();
        await passiveMux.StartAsync();

        var handle = activeMux.GetOrAddSession(7);
        await using (var transport = new HsmsGsGemTransport(handle, HsmsGsRole.Active, ownsHandle))
        {
            await transport.StartAsync();
            handle.IsSelected.ShouldBeTrue();
        }

        handle.IsSelected.ShouldBe(!ownsHandle);
    }

    private static GemEngine CreateChamberEngine(IGemTransport transport, ushort deviceId, double pressure, TimeProvider clock)
    {
        var engine = new GemEngine(transport, new GemOptions { DeviceId = deviceId, ModelName = $"CHAMBER-{deviceId}", TimeProvider = clock });
        engine.Variables.RegisterSvid(101, "Pressure", SecsItem.F8(pressure), "Torr");
        return engine;
    }

    private static async Task<TransportTestPair> CreateTransportPairAsync(GemTransportKind kind, ushort deviceId, TimeProvider timeProvider)
    {
        var eqConn = new FaultInjectionConnectionContext();
        var hostConn = new PeerFaultConnectionContext(eqConn);
        if (kind == GemTransportKind.Secs1)
        {
            var eqOpts = new Secs1Options { DeviceId = deviceId, IsMaster = false, T3ReplyTimeout = TimeSpan.FromSeconds(5), TimeProvider = timeProvider };
            var hostOpts = new Secs1Options { DeviceId = deviceId, IsMaster = true, T3ReplyTimeout = TimeSpan.FromSeconds(5), TimeProvider = timeProvider };
            return new TransportTestPair(new Secs1GemTransport(eqConn, eqOpts), new Secs1GemTransport(hostConn, hostOpts), hostConn, eqConn);
        }

        var eqMux = new HsmsGsMultiplexer(
            eqConn, new HsmsGsOptions { Role = HsmsGsRole.Passive, T3ReplyTimeout = TimeSpan.FromSeconds(5), TimeProvider = timeProvider });
        var hostMux = new HsmsGsMultiplexer(
            hostConn, new HsmsGsOptions { Role = HsmsGsRole.Active, T3ReplyTimeout = TimeSpan.FromSeconds(5), TimeProvider = timeProvider });
        await eqMux.StartAsync();
        await hostMux.StartAsync();
        return new TransportTestPair(
            new HsmsGsGemTransport(eqMux.GetOrAddSession(deviceId), HsmsGsRole.Passive, ownsHandle: true),
            new HsmsGsGemTransport(hostMux.GetOrAddSession(deviceId), HsmsGsRole.Active, ownsHandle: true),
            hostMux,
            eqMux,
            hostConn,
            eqConn);
    }

    private sealed class TransportTestPair(IGemTransport eqTransport, IGemTransport hostTransport, params IAsyncDisposable[] extras)
        : IAsyncDisposable
    {
        public IGemTransport EquipmentTransport => eqTransport;
        public IGemTransport HostTransport => hostTransport;
        public async ValueTask DisposeAsync()
        {
            await HostTransport.DisposeAsync();
            await EquipmentTransport.DisposeAsync();
            foreach (var extra in extras)
            {
                await extra.DisposeAsync();
            }
        }
    }

    private sealed class GemTransportHostClientAdapter(IGemTransport transport) : IHsmsClient
    {
        public bool IsConnected => transport.IsSelected;
        public bool IsSelected => transport.IsSelected;
        public ushort SessionId => transport.DeviceId;
        public event EventHandler<HsmsMessage>? PrimaryMessageReceived
        {
            add => transport.PrimaryMessageReceived += value;
            remove => transport.PrimaryMessageReceived -= value;
        }
        public Task ConnectAsync(CancellationToken ct = default) => transport.StartAsync(ct);
        public Task DisconnectAsync(CancellationToken ct = default) => transport.StopAsync(ct);
        public Task<HsmsMessage?> SendPrimaryAsync(byte stream, byte function, SecsItem? body = null, bool replyExpected = true, CancellationToken ct = default)
            => transport.SendPrimaryAsync(stream, function, body, replyExpected, ct);
        public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default) => transport.ReplyAsync(primary, body, ct);
        public Task LinktestAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class PeerFaultConnectionContext(FaultInjectionConnectionContext inner) : IConnectionContext
    {
        public string ConnectionId => $"{inner.ConnectionId}-peer";
        public string EndpointDescription => inner.EndpointDescription;
        public PipeReader Input => inner.PeerInput;
        public PipeWriter Output => inner.PeerOutput;
        public CancellationToken ConnectionClosed => inner.ConnectionClosed;
        public void Abort(string reason) => inner.Abort(reason);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
