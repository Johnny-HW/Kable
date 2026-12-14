namespace Kable.Modbus.Tests.Slave;

using System.Net;
using Common.Testing.Traits;
using Kable.Core;
using Kable.Modbus.Rtu;
using Kable.Modbus.Slave;
using Kable.Transports;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class ModbusRtuSlaveTests
{
    [Fact]
    public async Task RtuSlave_SupportedFunctions_RoundTripAndFilterUnitId()
    {
        var (client, server) = InMemoryConnectionContext.CreatePair();
        var store = new InMemoryModbusRegisterStore();
        store.SetHoldingRegister(5, 0x4321);

        await using var slave = new ModbusRtuSlave(store, server, unitId: 2);
        await slave.StartAsync();
        slave.IsRunning.ShouldBeTrue();

        await using var master = new ModbusRtuMaster(
            new SingleContextFactory(client),
            new ModbusRtuOptions { DefaultUnitId = 2, Timeout = TimeSpan.FromSeconds(2) });
        await master.ConnectAsync();

        ushort[] regs = await master.ReadHoldingRegistersAsync(5, 1, unitId: 2);
        regs.ShouldBe(new ushort[] { 0x4321 });

        await master.WriteSingleRegisterAsync(5, 0x9876, unitId: 2);
        store.GetHoldingRegister(5).ShouldBe((ushort)0x9876);

        await master.MaskWriteRegisterAsync(5, 0x00FF, 0x1200, unitId: 2);
        store.GetHoldingRegister(5).ShouldBe((ushort)0x1276);

        ushort[] rw = await master.ReadWriteMultipleRegistersAsync(5, 1, 6, new ushort[] { 0x5555 }, unitId: 2);
        rw.ShouldBe(new ushort[] { 0x1276 });
        store.GetHoldingRegister(6).ShouldBe((ushort)0x5555);
    }

    [Fact]
    public async Task RtuSlave_OtherUnitId_IgnoresRequestAndTimesOut()
    {
        var (client, server) = InMemoryConnectionContext.CreatePair();
        var store = new InMemoryModbusRegisterStore();
        store.SetHoldingRegister(0, 111);

        await using var slave = new ModbusRtuSlave(store, server, unitId: 5);
        await slave.StartAsync();

        await using var master = new ModbusRtuMaster(
            new SingleContextFactory(client),
            new ModbusRtuOptions { DefaultUnitId = 1, Timeout = TimeSpan.FromMilliseconds(120) });
        await master.ConnectAsync();

        await Should.ThrowAsync<Kable.Exceptions.DeviceTimeoutException>(() =>
            master.WriteSingleRegisterAsync(0, 222, unitId: 1));
        store.GetHoldingRegister(0).ShouldBe((ushort)111);
    }

    [Fact]
    public async Task RtuSlave_BroadcastWrites_ExecutesAndSuppressesReply()
    {
        var (client, server) = InMemoryConnectionContext.CreatePair();
        var store = new InMemoryModbusRegisterStore();

        await using var slave = new ModbusRtuSlave(store, server, unitId: 3);
        await slave.StartAsync();

        await using var master = new ModbusRtuMaster(
            new SingleContextFactory(client),
            new ModbusRtuOptions
            {
                DefaultUnitId = 3,
                AllowBroadcast = true,
                InterFrameDelay = TimeSpan.FromMilliseconds(15),
                Timeout = TimeSpan.FromSeconds(2)
            });
        await master.ConnectAsync();

        await master.WriteSingleRegisterAsync(10, 0xCAFE, unitId: 0);
        await master.WriteSingleCoilAsync(4, true, unitId: 0);
        await master.WriteMultipleRegistersAsync(12, [0x0001, 0x0002], unitId: 0);

        // Immediately perform a unicast read; if the slave had sent a broadcast reply,
        // ModbusRtuMasterCodec would immediately fail with a response mismatch!
        ushort[] read = await master.ReadHoldingRegistersAsync(10, 4, unitId: 3);
        read.ShouldBe(new ushort[] { 0xCAFE, 0, 0x0001, 0x0002 });
        store.GetCoil(4).ShouldBeTrue();
    }

    [Fact]
    public async Task RtuSlave_TcpListener_WorksWithCreateRtuOverTcp()
    {
        var store = new InMemoryModbusRegisterStore();
        store.SetHoldingRegister(0, 42);

        await using var listener = new TcpConnectionListener(IPAddress.Loopback, 0);
        int port = ((IPEndPoint)listener.LocalEndPoint).Port;

        await using var slave = new ModbusRtuSlave(store, listener, unitId: 1);
        await slave.StartAsync();

        await using var master = ModbusRtuMaster.CreateRtuOverTcp(
            "127.0.0.1",
            port,
            new ModbusRtuOptions { Timeout = TimeSpan.FromSeconds(3) });
        await master.ConnectAsync();

        await master.WriteSingleRegisterAsync(1, 99);
        (await master.ReadHoldingRegistersAsync(0, 2)).ShouldBe(new ushort[] { 42, 99 });
    }

    private sealed class SingleContextFactory(IConnectionContext context) : IConnectionFactory
    {
        public ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default) =>
            new(context);
    }
}
