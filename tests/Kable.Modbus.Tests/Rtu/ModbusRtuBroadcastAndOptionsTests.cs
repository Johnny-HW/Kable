namespace Kable.Modbus.Tests.Rtu;

using System.Buffers;
using System.Diagnostics;
using System.IO.Ports;
using System.Net;
using Common.Testing.Traits;
using Kable.Core.Checksums;
using Kable.Modbus.Rtu;
using Kable.Transports;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class ModbusRtuBroadcastAndOptionsTests
{
    [Fact]
    public void ToSerialPortOptions_AllSettings_PreservesValues()
    {
        var options = new ModbusRtuOptions
        {
            PortName = "COM7",
            BaudRate = 115200,
            Parity = Parity.None,
            DataBits = 8,
            StopBits = StopBits.One,
            DtrEnable = true,
            RtsEnable = true,
            Handshake = Handshake.RequestToSend,
            DiscardBuffersOnOpen = false,
            ReconnectCooldown = TimeSpan.FromMilliseconds(250)
        };

        SerialPortOptions serial = options.ToSerialPortOptions();

        serial.PortName.ShouldBe("COM7");
        serial.BaudRate.ShouldBe(115200);
        serial.Parity.ShouldBe(Parity.None);
        serial.DataBits.ShouldBe(8);
        serial.StopBits.ShouldBe(StopBits.One);
        serial.DtrEnable.ShouldBeTrue();
        serial.RtsEnable.ShouldBeTrue();
        serial.Handshake.ShouldBe(Handshake.RequestToSend);
        serial.DiscardBuffersOnOpen.ShouldBeFalse();
        serial.ReconnectCooldown.ShouldBe(TimeSpan.FromMilliseconds(250));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(15)]
    [InlineData(16)]
    public async Task BroadcastWrite_UnitZero_SendsAndWaitsInterFrameDelay(int function)
    {
        var options = new ModbusRtuOptions
        {
            AllowBroadcast = true,
            InterFrameDelay = TimeSpan.FromMilliseconds(40)
        };
        await using var link = await RtuTestLink.OpenAsync(options);

        long started = Stopwatch.GetTimestamp();
        Task writeTask = function switch
        {
            5 => link.Master.WriteSingleCoilAsync(0x0010, true, unitId: 0),
            6 => link.Master.WriteSingleRegisterAsync(0x0010, 0x1234, unitId: 0),
            15 => link.Master.WriteMultipleCoilsAsync(0x0010, [true, false, true], unitId: 0),
            _ => link.Master.WriteMultipleRegistersAsync(0x0010, [0x1111, 0x2222], unitId: 0)
        };

        byte[] frame = await link.ReadRequestAsync();
        frame[0].ShouldBe((byte)0);
        frame[1].ShouldBe((byte)function);

        await writeTask.WaitAsync(TimeSpan.FromSeconds(3));
        Stopwatch.GetElapsedTime(started).ShouldBeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(35));
        link.Master.IsConnected.ShouldBeTrue();

        // Subsequent unicast exchange still works cleanly on the same bus.
        var readTask = link.Master.ReadHoldingRegistersAsync(0, 1, unitId: 1);
        await link.ReadRequestAsync();
        await link.RespondAsync([1, 3, 2, 0x00, 0x2A]);
        (await readTask).ShouldBe(new ushort[] { 42 });
    }

    [Fact]
    public async Task BroadcastWrite_AllowBroadcastFalse_ThrowsArgumentOutOfRange()
    {
        await using var link = await RtuTestLink.OpenAsync(new ModbusRtuOptions { AllowBroadcast = false });

        await Should.ThrowAsync<ArgumentOutOfRangeException>(() =>
            link.Master.WriteSingleRegisterAsync(0, 1, unitId: 0));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() =>
            link.Master.WriteMultipleRegistersAsync(0, [1, 2], unitId: 0));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() =>
            link.Master.WriteSingleCoilAsync(0, true, unitId: 0));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() =>
            link.Master.WriteMultipleCoilsAsync(0, [true], unitId: 0));
        link.Master.IsConnected.ShouldBeTrue();
    }

    [Fact]
    public async Task CreateRtuOverTcp_TcpLoopback_ExchangesRtuFrames()
    {
        await using var listener = new TcpConnectionListener(IPAddress.Loopback, 0);
        int port = ((IPEndPoint)listener.LocalEndPoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serverTask = Task.Run(async () =>
        {
            await using var conn = await listener.AcceptAsync(cts.Token);
            var read = await conn.Input.ReadAsync(cts.Token);
            byte[] req = read.Buffer.Slice(0, 8).ToArray();
            conn.Input.AdvanceTo(read.Buffer.GetPosition(8));
            Crc16Modbus.Validate(req).ShouldBeTrue();
            req[0].ShouldBe((byte)1);
            req[1].ShouldBe((byte)3);

            byte[] resp = new byte[7];
            Crc16Modbus.Append([1, 3, 2, 0x12, 0x34], resp);
            await conn.Output.WriteAsync(resp, cts.Token);
        }, cts.Token);

        var rtuOptions = new ModbusRtuOptions
        {
            Parity = Parity.None,
            StopBits = StopBits.One,
            Timeout = TimeSpan.FromSeconds(2)
        };
        var tcpOptions = new TcpTransportOptions { NoDelay = true };

        await using var master = ModbusRtuMaster.CreateRtuOverTcp("127.0.0.1", port, rtuOptions, tcpOptions);
        await master.ConnectAsync(cts.Token);

        ushort[] values = await master.ReadHoldingRegistersAsync(0, 1, ct: cts.Token);
        values.ShouldBe(new ushort[] { 0x1234 });
        await serverTask;
    }
}
