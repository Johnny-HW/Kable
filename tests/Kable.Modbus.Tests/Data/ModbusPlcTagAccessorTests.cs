namespace Kable.Modbus.Tests.Data;

using System.Buffers.Binary;
using Kable.Core.Plc;
using Kable.Exceptions;
using Kable.Modbus.Messages;
using Kable.Modbus.Tests.Coils;
using Xunit;
using ModbusOrder = Kable.Modbus.Data.PlcDataOrder;

public sealed class ModbusPlcTagAccessorTests
{
    [Fact]
    public async Task TryReadAndWrite_SupportsHoldingInputCoilAndDiscreteAddresses()
    {
        var holding = new ushort[200];
        var input = new ushort[200];
        var coils = new bool[200];
        var discrete = new bool[200];
        input[10] = 0x1234;
        discrete[0] = true;

        var session = new ReplySession(req => Handle(req, holding, input, coils, discrete));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        IPlcTagAccessor accessor = new ModbusPlcTagAccessor(master);

        var writeHr = await accessor.TryWriteAsync("HR:100", 0x01020304);
        Assert.True(writeHr.IsSuccess);
        Assert.True(writeHr.Value);

        var readHr = await accessor.TryReadAsync<int>("HR:100");
        Assert.True(readHr.IsSuccess);
        Assert.Equal(0x01020304, readHr.Value);

        var readIr = await accessor.TryReadAsync<ushort>("ir:10");
        Assert.True(readIr.IsSuccess);
        Assert.Equal((ushort)0x1234, readIr.Value);

        var writeCoil = await accessor.TryWriteAsync("C:0", true);
        Assert.True(writeCoil.IsSuccess);
        var readCoil = await accessor.TryReadAsync<bool>("C:0");
        Assert.True(readCoil.IsSuccess);
        Assert.True(readCoil.Value);

        var readDi = await accessor.TryReadAsync<bool>("DI:0");
        Assert.True(readDi.IsSuccess);
        Assert.True(readDi.Value);
    }

    [Fact]
    public async Task TryReadBytes_ReadsRegisterBytesAndCoilsWithoutThrowing()
    {
        var holding = new ushort[200];
        holding[100] = 0x1234;
        holding[101] = 0x5678;

        var session = new ReplySession(req => Handle(req, holding, new ushort[200], new bool[200], new bool[200]));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        var accessor = new ModbusPlcTagAccessor(master, defaultOrder: ModbusOrder.BigEndian);

        var bytes3 = await accessor.TryReadBytesAsync("HR:100", 3);
        Assert.True(bytes3.IsSuccess);
        Assert.Equal(new byte[] { 0x12, 0x34, 0x56 }, bytes3.Value);

        var empty = await accessor.TryReadBytesAsync("HR:100", 0);
        Assert.True(empty.IsSuccess);
        Assert.Empty(empty.Value);
    }

    [Fact]
    public async Task Failures_AreReturnedAsNonThrowingPlcReadResult()
    {
        var session = new ReplySession(req =>
            req.FunctionCode == 3
                ? new ModbusTcpMessage(req.TransactionId, req.UnitId, 0x83, new byte[] { 2 })
                : throw new DeviceTimeoutException("timeout", TimeSpan.FromSeconds(1)));

        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        var accessor = new ModbusPlcTagAccessor(master);

        var badAddr = await accessor.TryReadAsync<ushort>("BAD:0");
        Assert.False(badAddr.IsSuccess);
        Assert.Equal("INVALID_ADDRESS", badAddr.ErrorCode);

        var readOnlyWrite = await accessor.TryWriteAsync("IR:10", (ushort)5);
        Assert.False(readOnlyWrite.IsSuccess);
        Assert.Equal("READ_ONLY", readOnlyWrite.ErrorCode);

        var readOnlyDi = await accessor.TryWriteAsync("DI:0", true);
        Assert.False(readOnlyDi.IsSuccess);
        Assert.Equal("READ_ONLY", readOnlyDi.ErrorCode);

        var modbusErr = await accessor.TryReadAsync<ushort>("HR:1");
        Assert.False(modbusErr.IsSuccess);
        Assert.Equal("MODBUS_0x02", modbusErr.ErrorCode);

        var timeoutErr = await accessor.TryReadAsync<ushort>("IR:1");
        Assert.False(timeoutErr.IsSuccess);
        Assert.Equal("TIMEOUT", timeoutErr.ErrorCode);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceled = await accessor.TryReadAsync<ushort>("HR:1", cts.Token);
        Assert.False(canceled.IsSuccess);
        Assert.Equal("CANCELED", canceled.ErrorCode);
    }

    private static ModbusTcpMessage Handle(
        ModbusTcpMessage req,
        ushort[] holding,
        ushort[] input,
        bool[] coils,
        bool[] discrete)
    {
        ushort addr = BinaryPrimitives.ReadUInt16BigEndian(req.Payload.Span[..2]);
        ushort arg = BinaryPrimitives.ReadUInt16BigEndian(req.Payload.Span[2..4]);
        switch (req.FunctionCode)
        {
            case 1 or 2:
            {
                bool[] src = req.FunctionCode == 1 ? coils : discrete;
                int byteCount = (arg + 7) / 8;
                byte[] payload = new byte[1 + byteCount];
                payload[0] = (byte)byteCount;
                for (int i = 0; i < arg; i++)
                {
                    if (src[addr + i])
                    {
                        payload[1 + i / 8] |= (byte)(1 << (i % 8));
                    }
                }
                return new(req.TransactionId, req.UnitId, req.FunctionCode, payload);
            }
            case 3 or 4:
            {
                ushort[] src = req.FunctionCode == 3 ? holding : input;
                byte[] payload = new byte[1 + arg * 2];
                payload[0] = (byte)(arg * 2);
                for (int i = 0; i < arg; i++)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(1 + i * 2, 2), src[addr + i]);
                }
                return new(req.TransactionId, req.UnitId, req.FunctionCode, payload);
            }
            case 5:
                coils[addr] = arg == 0xFF00;
                return new(req.TransactionId, req.UnitId, req.FunctionCode, req.Payload);
            case 6:
                holding[addr] = arg;
                return new(req.TransactionId, req.UnitId, req.FunctionCode, req.Payload);
            case 16:
                for (int i = 0; i < arg; i++)
                {
                    holding[addr + i] = BinaryPrimitives.ReadUInt16BigEndian(req.Payload.Span.Slice(5 + i * 2, 2));
                }
                return new(req.TransactionId, req.UnitId, req.FunctionCode, req.Payload[..4]);
            default:
                return new(req.TransactionId, req.UnitId, (byte)(req.FunctionCode | 0x80), new byte[] { 1 });
        }
    }
}
