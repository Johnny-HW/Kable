namespace Kable.Modbus.Tests.Faults;

using System.IO.Pipelines;
using Common.Testing.Traits;
using Kable.Core;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Modbus.Codecs;
using Kable.Modbus.Messages;
using Kable.Modbus.Rtu;
using Kable.Modbus.Slave;
using Kable.Testing.Faults;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class ModbusFaultRegressionTests
{
    [Fact]
    public async Task TcpMasterAndSlave_ByteDribbleFault_RoundTripsCleanly()
    {
        var dribble = new DribbleFaultPlan(chunkSize: 1, applyToInbound: true, applyToOutbound: true, yieldBetweenChunks: false);
        await using var faultContext = new FaultInjectionConnectionContext(dribble);
        var store = new InMemoryModbusRegisterStore();
        store.SetHoldingRegister(10, 0x1122);
        store.SetHoldingRegister(11, 0x3344);

        await using var slave = new ModbusTcpSlave(store, new SingleConnectionListener(new PeerConnectionContext(faultContext)));
        await slave.StartAsync();

        var session = new KableSession<ModbusTcpMessage>(
            new FaultInjectionConnectionFactory(faultContext),
            new ModbusTcpCodec());
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions { Timeout = TimeSpan.FromSeconds(3) });
        await master.ConnectAsync();

        ushort[] read = await master.ReadHoldingRegistersAsync(10, 2);
        read.ShouldBe(new ushort[] { 0x1122, 0x3344 });
        dribble.InboundChunksEmitted.ShouldBeGreaterThan(1);
        dribble.OutboundChunksEmitted.ShouldBeGreaterThan(1);

        await master.MaskWriteRegisterAsync(10, 0x00FF, 0xAA00);
        store.GetHoldingRegister(10).ShouldBe((ushort)0xAA22);
    }

    [Fact]
    public async Task TcpMaster_CoalescedPipelinedResponses_CorrelateByTransactionId()
    {
        var coalesce = new CoalesceFaultPlan(frameCount: 2, targetDirection: FaultDirection.Inbound);
        await using var faultContext = new FaultInjectionConnectionContext(coalesce);
        var store = new InMemoryModbusRegisterStore();
        store.SetHoldingRegister(0, 100);
        store.SetHoldingRegister(1, 200);

        await using var slave = new ModbusTcpSlave(store, new SingleConnectionListener(new PeerConnectionContext(faultContext)));
        await slave.StartAsync();

        var session = new KableSession<ModbusTcpMessage>(
            new FaultInjectionConnectionFactory(faultContext),
            new ModbusTcpCodec());
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions { Timeout = TimeSpan.FromSeconds(3) });
        await master.ConnectAsync();

        Task<ushort[]> t1 = master.ReadHoldingRegistersAsync(0, 1);
        await Task.Delay(30);
        t1.IsCompleted.ShouldBeFalse();
        Task<ushort[]> t2 = master.ReadHoldingRegistersAsync(1, 1);
        ushort[][] results = await Task.WhenAll(t1, t2);

        results[0].ShouldBe(new ushort[] { 100 });
        results[1].ShouldBe(new ushort[] { 200 });
        coalesce.CoalescedFlushes.ShouldBeGreaterThanOrEqualTo(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TcpMaster_HalfOpenBlackholeAndTcpReset_FailCleanly(bool tcpReset)
    {
        HalfOpenBlackholeFaultPlan fault = tcpReset
            ? HalfOpenBlackholeFaultPlan.TcpResetAfterFrames(0)
            : HalfOpenBlackholeFaultPlan.SilentAfterFrames(0);

        await using var faultContext = new FaultInjectionConnectionContext(fault);
        var store = new InMemoryModbusRegisterStore();

        await using var slave = new ModbusTcpSlave(store, new SingleConnectionListener(new PeerConnectionContext(faultContext)));
        await slave.StartAsync();

        var session = new KableSession<ModbusTcpMessage>(
            new FaultInjectionConnectionFactory(faultContext),
            new ModbusTcpCodec());
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions
        {
            Timeout = TimeSpan.FromMilliseconds(120)
        });
        await master.ConnectAsync();

        if (tcpReset)
        {
            await Should.ThrowAsync<DeviceDisconnectedException>(() => master.ReadHoldingRegistersAsync(0, 1));
            fault.ResetInjected.ShouldBeTrue();
        }
        else
        {
            await Should.ThrowAsync<DeviceTimeoutException>(() => master.ReadHoldingRegistersAsync(0, 1));
            fault.BlackholeTriggered.ShouldBeTrue();
        }
    }

    [Fact]
    public async Task RtuMasterAndSlave_DribbleAndLateReply_SurviveDribbleAndTimeoutLateReply()
    {
        var dribble = new DribbleFaultPlan(chunkSize: 1, applyToInbound: true, applyToOutbound: true, yieldBetweenChunks: false);
        await using var faultContext = new FaultInjectionConnectionContext(dribble);
        var store = new InMemoryModbusRegisterStore();
        store.SetHoldingRegister(0, 0x0042);

        await using var slave = new ModbusRtuSlave(store, new PeerConnectionContext(faultContext), unitId: 1);
        await slave.StartAsync();

        await using var master = new ModbusRtuMaster(
            new FaultInjectionConnectionFactory(faultContext),
            new ModbusRtuOptions { DefaultUnitId = 1, Timeout = TimeSpan.FromSeconds(3) });
        await master.ConnectAsync();

        ushort[] largeWrite = Enumerable.Range(1, 124).Select(i => (ushort)i).ToArray();
        await master.WriteMultipleRegistersChunkedAsync(10, largeWrite);
        ushort[] readBack = await master.ReadHoldingRegistersChunkedAsync(10, 124);
        readBack.ShouldBe(largeWrite);

        // Late-reply fault on a separate RTU link triggers DeviceTimeoutException cleanly.
        var latePlan = new LateReplyFaultPlan(TimeSpan.FromMilliseconds(250), deliverAfterDelay: true);
        await using var lateContext = new FaultInjectionConnectionContext(latePlan);
        await using var lateSlave = new ModbusRtuSlave(store, new PeerConnectionContext(lateContext), unitId: 1);
        await lateSlave.StartAsync();

        await using var lateMaster = new ModbusRtuMaster(
            new FaultInjectionConnectionFactory(lateContext),
            new ModbusRtuOptions { DefaultUnitId = 1, Timeout = TimeSpan.FromMilliseconds(80) });
        await lateMaster.ConnectAsync();

        await Should.ThrowAsync<DeviceTimeoutException>(() => lateMaster.ReadHoldingRegistersAsync(0, 1));
        lateMaster.IsConnected.ShouldBeFalse();
        latePlan.DelayedCount.ShouldBe(1);
    }

    private sealed class PeerConnectionContext(FaultInjectionConnectionContext inner) : IConnectionContext
    {
        public string ConnectionId => $"{inner.ConnectionId}-peer";
        public string EndpointDescription => inner.EndpointDescription;
        public PipeReader Input => inner.PeerInput;
        public PipeWriter Output => inner.PeerOutput;
        public CancellationToken ConnectionClosed => inner.ConnectionClosed;
        public void Abort(string reason) => inner.Abort(reason);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SingleConnectionListener(IConnectionContext connection) : IConnectionListener
    {
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _accepted;

        public async ValueTask<IConnectionContext> AcceptAsync(CancellationToken ct = default)
        {
            if (Interlocked.Exchange(ref _accepted, 1) == 0)
            {
                return connection;
            }

            await _stopped.Task.WaitAsync(ct);
            throw new OperationCanceledException(ct);
        }

        public void Stop() => _stopped.TrySetResult();

        public ValueTask DisposeAsync()
        {
            Stop();
            return ValueTask.CompletedTask;
        }
    }
}
