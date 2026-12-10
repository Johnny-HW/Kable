namespace Kable.Modbus.Tests.Rtu;

using System.Buffers;
using System.Diagnostics;
using System.IO.Ports;
using System.Net;
using Kable.Core.Checksums;
using Kable.Modbus.Rtu;
using Kable.Transports;
using Xunit;

public sealed class ModbusRtuBroadcastAndOptionsTests
{
    [Fact]
    public void SerialPortOptions_PassthroughPreservesAllSettings()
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

        Assert.Equal("COM7", serial.PortName);
        Assert.Equal(115200, serial.BaudRate);
        Assert.Equal(Parity.None, serial.Parity);
        Assert.Equal(8, serial.DataBits);
        Assert.Equal(StopBits.One, serial.StopBits);
        Assert.True(serial.DtrEnable);
        Assert.True(serial.RtsEnable);
        Assert.Equal(Handshake.RequestToSend, serial.Handshake);
        Assert.False(serial.DiscardBuffersOnOpen);
        Assert.Equal(TimeSpan.FromMilliseconds(250), serial.ReconnectCooldown);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(15)]
    [InlineData(16)]
    public async Task BroadcastWrite_SendsWithoutAwaitingReplyAndWaitsInterFrameDelay(int function)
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
        Assert.Equal((byte)0, frame[0]);
        Assert.Equal((byte)function, frame[1]);

        await writeTask.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(35));
        Assert.True(link.Master.IsConnected);

        // Subsequent unicast exchange still works cleanly on the same bus.
        var readTask = link.Master.ReadHoldingRegistersAsync(0, 1, unitId: 1);
        await link.ReadRequestAsync();
        await link.RespondAsync([1, 3, 2, 0x00, 0x2A]);
        Assert.Equal(new ushort[] { 42 }, await readTask);
    }

    [Fact]
    public async Task BroadcastWrite_RejectedWhenAllowBroadcastIsFalse()
    {
        await using var link = await RtuTestLink.OpenAsync(new ModbusRtuOptions { AllowBroadcast = false });

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            link.Master.WriteSingleRegisterAsync(0, 1, unitId: 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            link.Master.WriteMultipleRegistersAsync(0, [1, 2], unitId: 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            link.Master.WriteSingleCoilAsync(0, true, unitId: 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            link.Master.WriteMultipleCoilsAsync(0, [true], unitId: 0));
        Assert.True(link.Master.IsConnected);
    }

    [Fact]
    public async Task CreateRtuOverTcp_ExchangesRtuFramesOverTcpLoopback()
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
            Assert.True(Crc16Modbus.Validate(req));
            Assert.Equal((byte)1, req[0]);
            Assert.Equal((byte)3, req[1]);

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
        Assert.Equal(new ushort[] { 0x1234 }, values);
        await serverTask;
    }
}
