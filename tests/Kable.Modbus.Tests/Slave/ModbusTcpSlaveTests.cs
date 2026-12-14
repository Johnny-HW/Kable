namespace Kable.Modbus.Tests.Slave;

using System.Net;
using Common.Testing.Traits;
using Kable.Modbus.Messages;
using Kable.Modbus.Slave;
using Kable.Modbus.Tests.Coils;
using Kable.Transports;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class ModbusTcpSlaveTests
{
    [Fact]
    public async Task TcpSlave_SupportedFunctionCodes_HandleRequestsAndRaiseChangeEvents()
    {
        var store = new InMemoryModbusRegisterStore();
        store.SetDiscreteInput(3, true);
        store.SetInputRegister(4, 0xABCD);

        var coilEvents = new List<ModbusCoilChangedEventArgs>();
        var regEvents = new List<ModbusRegisterChangedEventArgs>();
        store.CoilsChanged += (_, e) => coilEvents.Add(e);
        store.HoldingRegistersChanged += (_, e) => regEvents.Add(e);

        await using var slave = new ModbusTcpSlave(store, port: 0, listenAddress: IPAddress.Loopback);
        await slave.StartAsync();
        slave.IsRunning.ShouldBeTrue();

        await using var master = new ModbusTcpMaster(new ModbusTcpOptions
        {
            Host = "127.0.0.1",
            Port = slave.Port,
            Timeout = TimeSpan.FromSeconds(3)
        });
        await master.ConnectAsync();

        // FC05 & FC01
        await master.WriteSingleCoilAsync(2, true);
        bool[] coils = await master.ReadCoilsAsync(0, 5);
        coils.ShouldBe(new[] { false, false, true, false, false });

        // FC0F (15)
        await master.WriteMultipleCoilsAsync(10, [true, false, true, true]);
        bool[] multiCoils = await master.ReadCoilsAsync(10, 4);
        multiCoils.ShouldBe(new[] { true, false, true, true });

        // FC02 & FC04
        bool[] discrete = await master.ReadDiscreteInputsAsync(2, 2);
        discrete.ShouldBe(new[] { false, true });
        (await master.ReadInputRegistersAsync(4, 1)).ShouldBe(new ushort[] { 0xABCD });

        // FC06 & FC03
        await master.WriteSingleRegisterAsync(1, 0x1234);
        (await master.ReadHoldingRegistersAsync(1, 1)).ShouldBe(new ushort[] { 0x1234 });

        // FC10 (16)
        await master.WriteMultipleRegistersAsync(20, [0x0012, 0x0034]);
        (await master.ReadHoldingRegistersAsync(20, 2)).ShouldBe(new ushort[] { 0x0012, 0x0034 });

        // FC16 (22 / Mask Write): (0x0012 & 0x00F2) | (0x0025 & ~0x00F2) = 0x0017
        await master.MaskWriteRegisterAsync(20, 0x00F2, 0x0025);
        (await master.ReadHoldingRegistersAsync(20, 1)).ShouldBe(new ushort[] { 0x0017 });

        // FC17 (23 / Read-Write Multiple): write first, then read back
        ushort[] fc23 = await master.ReadWriteMultipleRegistersAsync(20, 2, 20, new ushort[] { 0x9999 });
        fc23.ShouldBe(new ushort[] { 0x9999, 0x0034 });

        coilEvents.Count.ShouldBe(2);
        regEvents.Count.ShouldBeGreaterThanOrEqualTo(4);
    }

    [Fact]
    public async Task TcpSlave_MultipleClients_ServeConcurrently()
    {
        var store = new InMemoryModbusRegisterStore();
        store.SetHoldingRegister(0, 777);

        await using var slave = new ModbusTcpSlave(store, port: 0, listenAddress: IPAddress.Loopback);
        await slave.StartAsync();

        var opts = new ModbusTcpOptions { Host = "127.0.0.1", Port = slave.Port, Timeout = TimeSpan.FromSeconds(3) };
        await using var m1 = new ModbusTcpMaster(opts);
        await using var m2 = new ModbusTcpMaster(opts);
        await Task.WhenAll(m1.ConnectAsync(), m2.ConnectAsync());

        ushort[] r1 = await m1.ReadHoldingRegistersAsync(0, 1);
        ushort[] r2 = await m2.ReadHoldingRegistersAsync(0, 1);
        r1.ShouldBe(new ushort[] { 777 });
        r2.ShouldBe(new ushort[] { 777 });
        slave.ActiveSessionCount.ShouldBe(2);
    }

    [Fact]
    public async Task TcpSlave_ReturnsStandardExceptions01_02_03()
    {
        var store = new InMemoryModbusRegisterStore(
            coilCount: 16,
            discreteInputCount: 16,
            holdingRegisterCount: 16,
            inputRegisterCount: 16);

        await using var slave = new ModbusTcpSlave(store, port: 0, listenAddress: IPAddress.Loopback);
        await slave.StartAsync();

        // 0x02 Illegal Data Address via ModbusTcpMaster
        await using var master = new ModbusTcpMaster(new ModbusTcpOptions
        {
            Host = "127.0.0.1",
            Port = slave.Port,
            Timeout = TimeSpan.FromSeconds(3)
        });
        await master.ConnectAsync();

        var ex02 = await Should.ThrowAsync<ModbusException>(() => master.ReadHoldingRegistersAsync(16, 1));
        ex02.ExceptionCode.ShouldBe((byte)0x02);

        // Raw TCP session to test 0x01 Illegal Function and 0x03 Illegal Data Value
        var rawSession = new Kable.Engine.KableSession<ModbusTcpMessage>(
            new TcpConnectionFactory("127.0.0.1", slave.Port),
            new Kable.Modbus.Codecs.ModbusTcpCodec());
        await using (rawSession)
        {
            await rawSession.StartAsync();

            var resp01 = await rawSession.RequestAsync<ModbusTcpMessage>(
                new ModbusTcpMessage(1, 1, 0x07, new byte[] { 0, 0, 0, 1 }),
                TimeSpan.FromSeconds(2));
            resp01.FunctionCode.ShouldBe((byte)0x87);
            resp01.ExceptionCode.ShouldBe((byte)0x01);

            var resp03Qty = await rawSession.RequestAsync<ModbusTcpMessage>(
                new ModbusTcpMessage(2, 1, 0x03, new byte[] { 0, 0, 0, 126 }),
                TimeSpan.FromSeconds(2));
            resp03Qty.FunctionCode.ShouldBe((byte)0x83);
            resp03Qty.ExceptionCode.ShouldBe((byte)0x03);

            var resp03CoilVal = await rawSession.RequestAsync<ModbusTcpMessage>(
                new ModbusTcpMessage(3, 1, 0x05, new byte[] { 0, 0, 0x12, 0x34 }),
                TimeSpan.FromSeconds(2));
            resp03CoilVal.FunctionCode.ShouldBe((byte)0x85);
            resp03CoilVal.ExceptionCode.ShouldBe((byte)0x03);
        }
    }
}
